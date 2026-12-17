using System.Net;
using CliTools.Core.Config;

namespace CliTools.Web.Tests;

public class LocalSessionTests
{
    [Fact]
    public async Task LocalPanelRequiresOneTimeLaunchAndSameOrigin()
    {
        var root = Directory.CreateTempSubdirectory("clitools-web-");
        try
        {
            var config = new AppConfig
            {
                ListenUrl = "http://127.0.0.1:0", UserProfile = root.FullName,
                ClaudeHome = Path.Combine(root.FullName, ".claude"),
                CodexHome = Path.Combine(root.FullName, ".codex"),
                CodexCliPath = "not-installed", SyncStatePath = Path.Combine(root.FullName, "sync.json"),
                ConfigDir = root.FullName, DataDir = root.FullName
            };
            var session = new LocalSession();
            await using var app = Program.Build(config, session);
            await app.StartAsync();
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
                { BaseAddress = new Uri(app.Urls.Single()) };
            var origin = client.BaseAddress.GetLeftPart(UriPartial.Authority);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/dashboard")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/dashboard/sync/preview")).StatusCode);
            Assert.Equal("""{"ok":true}""", await client.GetStringAsync("/api/health"));
            client.DefaultRequestHeaders.Host = "example.org";
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/")).StatusCode);
            client.DefaultRequestHeaders.Host = null;

            client.DefaultRequestHeaders.Add("Origin", origin);
            client.DefaultRequestHeaders.Add("X-CliTools-Ticket", session.NewTicket());
            using var login = await client.PostAsync("/open", null);
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/open", null)).StatusCode);
            client.DefaultRequestHeaders.Clear();

            foreach (var tab in new[] { "chats", "sync", "plugins", "usage", "cache" })
            {
                using var page = await client.GetAsync("/dashboard?tab=" + tab);
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.True(page.Headers.CacheControl?.NoStore);
                Assert.Contains("<title>CliTools</title>", await page.Content.ReadAsStringAsync());
            }

            const string action = "/dashboard/sync/apply";
            using var emptySelection = new FormUrlEncodedContent(new Dictionary<string, string> { ["selection"] = "1" });
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(action, emptySelection)).StatusCode);
            client.DefaultRequestHeaders.Add("Origin", "http://localhost:1234");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(action, emptySelection)).StatusCode);
            client.DefaultRequestHeaders.Remove("Origin");
            client.DefaultRequestHeaders.Add("Origin", origin);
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
}
