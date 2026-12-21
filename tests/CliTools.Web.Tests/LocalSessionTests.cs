using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using CliTools.Core.Config;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CliTools.Web.Tests;

public class LocalSessionTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task TrustedBrowserSurvivesRestartButDoesNotAuthorizeAnotherProfile()
    {
        var root = Directory.CreateTempSubdirectory("clitools-remember-");
        try
        {
            var config = TestConfig(root.FullName);
            var session = new LocalSession();
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
            using var browser = new HttpClient(handler);
            const string dashboard = "/dashboard?tab=usage";
            await using (var app = Program.Start(config, session))
            {
                var origin = app.Urls.Single();
                using var launch = new HttpRequestMessage(HttpMethod.Post, origin + "/open");
                launch.Headers.Add("Origin", origin);
                launch.Headers.Add("X-CliTools-Ticket", session.NewTicket());
                using var response = await browser.SendAsync(launch);
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                var cookie = handler.CookieContainer.GetCookies(new Uri(origin + dashboard))["CliTools.Session"];
                Assert.NotNull(cookie);
                Assert.True(cookie.HttpOnly);
                Assert.Equal("/dashboard", cookie.Path);
                Assert.InRange(cookie.Expires.ToUniversalTime(), DateTime.UtcNow.AddDays(30).AddMinutes(-1),
                    DateTime.UtcNow.AddDays(30).AddMinutes(1));
                Assert.True(response.Headers.GetValues("Set-Cookie").Single().Contains("samesite=strict",
                    StringComparison.OrdinalIgnoreCase));
                await app.StopAsync();
            }

            await using (var restarted = Program.Start(config, new LocalSession()))
            {
                var url = restarted.Urls.Single() + dashboard;
                using var fresh = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
                Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.GetAsync(url)).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(url)).StatusCode);
                var options = restarted.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                    .Get(CookieAuthenticationDefaults.AuthenticationScheme);
                options.TimeProvider = new Clock(DateTimeOffset.UtcNow.AddDays(29));
                Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(url)).StatusCode);
                options.TimeProvider = new Clock(DateTimeOffset.UtcNow.AddDays(31));
                Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(url)).StatusCode);
                await restarted.StopAsync();
            }

            var other = TestConfig(root.CreateSubdirectory("other").FullName);
            await using var different = Program.Start(other, new LocalSession());
            Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(different.Urls.Single() + dashboard)).StatusCode);
            await different.StopAsync();
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static int FindTestPortBlock()
    {
        // Parallel HTTP clients can take the next ephemeral port before the dashboard starts.
        for (var attempt = 0; ; attempt++)
        {
            var port = Random.Shared.Next(20_000, 40_000);
            using var first = new TcpListener(IPAddress.Loopback, port);
            using var second = new TcpListener(IPAddress.Loopback, port + 1);
            using var third = new TcpListener(IPAddress.Loopback, port + 2);
            try
            {
                first.Start();
                second.Start();
                third.Start();
                return port;
            }
            catch (SocketException) when (attempt < 9) { }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LocalPanelRequiresOneTimeLaunchAndSameOrigin(int occupied)
    {
        var root = Directory.CreateTempSubdirectory("clitools-web-");
        try
        {
            var port = occupied == 0 ? 0 : FindTestPortBlock();
            using var first = new TcpListener(IPAddress.Loopback, port);
            using var second = new TcpListener(IPAddress.Loopback, port + 1);
            if (occupied > 0) first.Start();
            if (occupied == 2) second.Start();
            var config = TestConfig(root.FullName, occupied == 0 ? "http://127.0.0.1:0" : $"http://localhost:{port}");
            var session = new LocalSession();
            await using var app = Program.Start(config, session);
            if (occupied > 0) Assert.Equal($"http://localhost:{port + occupied}", app.Urls.Single());
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
                { BaseAddress = new Uri(app.Urls.Single()) };
            var origin = client.BaseAddress.GetLeftPart(UriPartial.Authority);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/dashboard")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/dashboard/sync/preview")).StatusCode);
            Assert.Equal("""{"ok":true}""", await client.GetStringAsync("/api/health"));
            Assert.Equal(TimeSpan.MaxValue, session.DashboardIdle);
            client.DefaultRequestHeaders.Host = "example.org";
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/")).StatusCode);
            client.DefaultRequestHeaders.Host = null;

            client.DefaultRequestHeaders.Add("Origin", origin);
            client.DefaultRequestHeaders.Add("X-CliTools-Ticket", session.NewTicket());
            Assert.False(WindowsUpdate.CanInstallAutomatically(session.DashboardIdle));
            using var login = await client.PostAsync("/open", null);
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/open", null)).StatusCode);
            client.DefaultRequestHeaders.Clear();

            foreach (var tab in new[] { "chats", "sync", "plugins", "usage", "cache" })
            {
                var beforeRequest = Stopwatch.GetTimestamp();
                using var page = await client.GetAsync("/dashboard?tab=" + tab);
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.True(session.DashboardIdle <= Stopwatch.GetElapsedTime(beforeRequest));
                Assert.True(page.Headers.CacheControl?.NoStore);
                var html = await page.Content.ReadAsStringAsync();
                Assert.Contains("<title>CliTools</title>", html);
                if (tab == "usage")
                {
                    Assert.Contains("https://claude.ai/settings/usage", html);
                    Assert.Contains("VS Code", html);
                    Assert.DoesNotContain(".credentials.json", html);
                    Assert.DoesNotContain("auth.json", html);
                }
            }

            const string signIn = "/dashboard/usage/claude/login";
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(signIn, null)).StatusCode);
            const string action = "/dashboard/sync/apply";
            using var emptySelection = new FormUrlEncodedContent(new Dictionary<string, string> { ["selection"] = "1" });
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(action, emptySelection)).StatusCode);
            client.DefaultRequestHeaders.Add("Origin", "http://localhost:1234");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(action, emptySelection)).StatusCode);
            client.DefaultRequestHeaders.Remove("Origin");
            client.DefaultRequestHeaders.Add("Origin", origin);
            using var noClient = await client.PostAsync(signIn, null);
            Assert.Contains("kind=err", noClient.Headers.Location!.ToString());
            using var background = new HttpRequestMessage(HttpMethod.Post, signIn);
            background.Headers.Add("Accept", "application/json");
            using var result = await client.SendAsync(background);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            Assert.Equal("""{"ok":false}""", await result.Content.ReadAsStringAsync());
            using var response = await client.PostAsync(action, emptySelection);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("kind=err", response.Headers.Location!.ToString());
            Assert.False(File.Exists(config.SyncStatePath));
            await app.StopAsync();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    internal static AppConfig TestConfig(string root, string url = "http://127.0.0.1:0") => new()
    {
        ListenUrl = url, UserProfile = root,
        ClaudeHome = Path.Combine(root, ".claude"), CodexHome = Path.Combine(root, ".codex"),
        CodexCliPath = "not-installed", SyncStatePath = Path.Combine(root, "sync.json"),
        ConfigDir = root, DataDir = root
    };
}
