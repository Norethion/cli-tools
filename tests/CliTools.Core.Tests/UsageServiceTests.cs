using System.Globalization;
using System.Text.Json;
using CliTools.Core.Localization;
using CliTools.Core.Models;
using CliTools.Core.Usage;

namespace CliTools.Core.Tests;

public class UsageServiceTests
{
    private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement;

    [Fact]
    public async Task GetAllAsync_AlwaysFetchesFreshUsageForBothAgents()
    {
        using var env = new SyncEnvironment();
        File.WriteAllText(env.Config.ClaudeCredentialsPath,
            """{"claudeAiOauth":{"accessToken":"fixture-token"}}""");
        File.WriteAllText(env.Config.CodexAuthPath,
            """{"tokens":{"access_token":"fixture-token"}}""");
        using var handler = new UsageHandler();
        using var client = new HttpClient(handler);
        var usage = new UsageService(env.Config, new ClientFactory(client));

        var first = await usage.GetAllAsync();
        var refreshed = await usage.GetAllAsync();

        Assert.Equal(4, handler.Requests);
        Assert.Equal(1, first[AgentKind.Claude].CurrentSession!.Percent);
        Assert.Equal(2, first[AgentKind.Codex].CurrentSession!.Percent);
        Assert.Equal(3, refreshed[AgentKind.Claude].CurrentSession!.Percent);
        Assert.Equal(4, refreshed[AgentKind.Codex].CurrentSession!.Percent);
    }

    [Theory]
    [InlineData(AgentKind.Claude, true)]
    [InlineData(AgentKind.Claude, false)]
    [InlineData(AgentKind.Codex, true)]
    [InlineData(AgentKind.Codex, false)]
    public async Task UnauthorizedRetriesOnlyIfClientReplacedCredentials(AgentKind agent, bool changed)
    {
        using var env = new SyncEnvironment();
        var claude = agent == AgentKind.Claude;
        var path = claude ? env.Config.ClaudeCredentialsPath : env.Config.CodexAuthPath;
        var before = Guid.NewGuid().ToString();
        var after = Guid.NewGuid().ToString();
        void Save(string value) => File.WriteAllText(path, claude
            ? JsonSerializer.Serialize(new { claudeAiOauth = new { accessToken = value } })
            : JsonSerializer.Serialize(new { tokens = new { access_token = value, account_id = "example" } }));
        Save(before);
        var attempts = 0;
        using var client = new HttpClient(new CallbackHandler(request =>
        {
            Assert.Equal(claude ? "https://api.anthropic.com/api/oauth/usage" : "https://chatgpt.com/backend-api/wham/usage",
                request.RequestUri!.AbsoluteUri);
            Assert.Equal(claude, request.Headers.Contains("anthropic-beta"));
            Assert.Equal(!claude, request.Headers.Contains("chatgpt-account-id"));
            Assert.Equal(attempts++ == 0 ? before : after, request.Headers.Authorization!.Parameter);
            if (attempts == 1)
            {
                if (changed) Save(after);
                return new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized);
            }
            return new HttpResponseMessage { Content = new StringContent("{}") };
        }));
        var result = await new UsageService(env.Config, new ClientFactory(client)).GetAsync(agent);
        Assert.Equal(changed ? 2 : 1, attempts);
        Assert.Equal(changed, result.Ok);
        Assert.Equal(!changed, result.NeedsLogin);
        Assert.DoesNotContain(before, result.ToString());
        Assert.DoesNotContain(after, result.ToString());
    }

    [Fact]
    public async Task RejectsInvalidHeadersAndHidesLocalPathsAndTransportErrors()
    {
        using var env = new SyncEnvironment();
        var marker = Guid.NewGuid().ToString();
        var calls = 0;
        using var client = new HttpClient(new CallbackHandler(_ =>
        {
            calls++;
            throw new HttpRequestException(marker);
        }));
        var service = new UsageService(env.Config, new ClientFactory(client));
        foreach (var value in new[] { marker + "\r\ninjected: 1", marker })
        {
            File.WriteAllText(env.Config.ClaudeCredentialsPath,
                JsonSerializer.Serialize(new { claudeAiOauth = new { accessToken = value } }));
            var result = await service.GetAsync(AgentKind.Claude);
            Assert.False(result.Ok);
            Assert.DoesNotContain(marker, result.Error);
        }
        Assert.Equal(1, calls);
        File.WriteAllText(env.Config.CodexAuthPath, "[]");
        var codex = await service.GetAsync(AgentKind.Codex);
        Assert.False(codex.Ok);
        Assert.DoesNotContain(env.Root, codex.Error);
    }

    private sealed class CallbackHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(send(request));
    }

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class UsageHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            var body = request.RequestUri!.Host == "api.anthropic.com"
                ? JsonSerializer.Serialize(new { five_hour = new { utilization = Requests } })
                : JsonSerializer.Serialize(new { rate_limit = new { secondary_window = new
                    { used_percent = Requests, limit_window_seconds = 18000 } } });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new StringContent(body) });
        }
    }

    [Fact]
    public void ParseClaude_ReadsSessionAndWeeklyBuckets()
    {
        var snapshot = UsageService.ParseClaude(Json("""
            {
              "five_hour": {"utilization": 46.0, "resets_at": "2026-08-14T10:10:00+00:00"},
              "seven_day": {"utilization": 61.0, "resets_at": "2026-08-18T20:00:00+00:00"},
              "seven_day_opus": null
            }
            """), "max");

        Assert.True(snapshot.Ok);
        Assert.Equal(46.0, snapshot.CurrentSession!.Percent);
        Assert.Equal(Ui.WeeklyAll, Assert.Single(snapshot.Windows).Label);
        Assert.Equal("max", snapshot.Plan);
    }

    [Fact]
    public void ParseClaude_DoesNotExposeUnrecognizedFields()
    {
        var snapshot = UsageService.ParseClaude(Json("""{"something_new": 1}"""), null);

        Assert.True(snapshot.Ok);
        Assert.False(snapshot.HasRows);
        Assert.DoesNotContain("something_new", JsonSerializer.Serialize(snapshot));
    }

    [Fact]
    public void ParseClaude_IgnoresExtraUsageWhenDisabled()
    {
        var snapshot = UsageService.ParseClaude(Json("""
            {"five_hour":{"utilization":1.0},"extra_usage":{"is_enabled":false,"monthly_limit":50}}
            """), null);

        Assert.Null(snapshot.Extra);
    }

    [Fact]
    public void ParseCodex_PromotesShorterWindowToCurrentSession()
    {
        var snapshot = UsageService.ParseCodex(Json("""
            {
              "plan_type": "pro",
              "email": "a@b.c",
              "rate_limit": {
                "limit_reached": false,
                "primary_window": {"used_percent": 18, "limit_window_seconds": 604800, "reset_at": 1787204608},
                "secondary_window": {"used_percent": 4, "limit_window_seconds": 18000, "reset_at": 1786700000}
              }
            }
            """));

        Assert.Equal(4, snapshot.CurrentSession!.Percent);
        Assert.Equal(string.Format(Ui.Hours, 5), snapshot.CurrentSession.Label);
        Assert.Equal(Ui.Weekly, Assert.Single(snapshot.Windows).Label);
        Assert.Equal("pro", snapshot.Plan);
    }

    [Fact]
    public void ParseCodex_UsesWeeklyWindowAloneWhenThereIsNoSecondary()
    {
        var snapshot = UsageService.ParseCodex(Json("""
            {"rate_limit":{"primary_window":{"used_percent":18,"limit_window_seconds":604800,"reset_at":1787204608}}}
            """));

        Assert.Null(snapshot.CurrentSession);
        Assert.Equal(18, Assert.Single(snapshot.Windows).Percent);
    }

    [Fact]
    public void ParseCodex_IncludesPerModelSubLimits()
    {
        var snapshot = UsageService.ParseCodex(Json("""
            {
              "rate_limit": {"primary_window": {"used_percent": 18, "limit_window_seconds": 604800}},
              "additional_rate_limits": [
                {"limit_name": "GPT-5.3-Codex-Spark",
                 "rate_limit": {"primary_window": {"used_percent": 0, "limit_window_seconds": 604800}}}
              ]
            }
            """));

        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal("GPT-5.3-Codex-Spark", snapshot.Windows[1].Label);
    }

    [Fact]
    public void ParseCodex_SurfacesLimitReachedFlag()
    {
        var snapshot = UsageService.ParseCodex(Json("""
            {"rate_limit":{"limit_reached":true,"primary_window":{"used_percent":100,"limit_window_seconds":604800}}}
            """));

        Assert.True(snapshot.LimitReached);
    }

    [Theory]
    [InlineData(604800, "Haftalık", "Weekly")]
    [InlineData(1209600, "2 haftalık", "2-week window")]
    [InlineData(86400, "1 günlük", "1-day window")]
    [InlineData(18000, "5 saatlik", "5-hour window")]
    public void WindowLabel_DescribesTheRollingWindow(int seconds, string turkish, string english)
    {
        var window = Json($$"""{"limit_window_seconds":{{seconds}}}""");
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal(turkish, UsageService.WindowLabel(window));
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(english, UsageService.WindowLabel(window));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
