using System.Text.Json;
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
        Assert.Equal("Haftalık · tümü", Assert.Single(snapshot.Windows).Label);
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
        Assert.Equal("5 saatlik", snapshot.CurrentSession.Label);
        Assert.Equal("Haftalık", Assert.Single(snapshot.Windows).Label);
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
    [InlineData(604800, "Haftalık")]
    [InlineData(1209600, "2 haftalık")]
    [InlineData(86400, "1 günlük")]
    [InlineData(18000, "5 saatlik")]
    public void WindowLabel_DescribesTheRollingWindow(int seconds, string expected)
        => Assert.Equal(expected, UsageService.WindowLabel(Json($$"""{"limit_window_seconds":{{seconds}}}""")));
}
