using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using CliTools.Core.Config;

namespace CliTools.Web.Tests;

public class LocalSessionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LocalPanelRequiresOneTimeLaunchAndSameOrigin(int occupied)
    {
        var root = Directory.CreateTempSubdirectory("clitools-web-");
        try
        {
            using var first = new TcpListener(IPAddress.Loopback, 0);
            first.Start();
            var port = ((IPEndPoint)first.LocalEndpoint).Port;
            using var second = new TcpListener(IPAddress.Loopback, port + 1);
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
