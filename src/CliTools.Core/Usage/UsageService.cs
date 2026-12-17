using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;
using CliTools.Core.Localization;

namespace CliTools.Core.Usage;

public sealed class UsageService(AppConfig config, IHttpClientFactory httpClientFactory)
{
    private const string ClaudeUsageUrl = "https://api.anthropic.com/api/oauth/usage";
    private const string CodexUsageUrl = "https://chatgpt.com/backend-api/wham/usage";

    public async Task<IReadOnlyDictionary<AgentKind, UsageSnapshot>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var claude = GetAsync(AgentKind.Claude, cancellationToken);
        var codex = GetAsync(AgentKind.Codex, cancellationToken);
        return new Dictionary<AgentKind, UsageSnapshot>
        {
            [AgentKind.Claude] = await claude,
            [AgentKind.Codex] = await codex,
        };
    }

    public async Task<UsageSnapshot> GetAsync(AgentKind agent, CancellationToken cancellationToken = default)
    {
        var claude = agent == AgentKind.Claude;
        var path = claude ? config.ClaudeCredentialsPath : config.CodexAuthPath;
        var login = UsageSnapshot.Failed(claude
            ? Ui.ClaudeLoginRequired
            : Ui.CodexLoginRequired) with { NeedsLogin = true };
        string? rejected = null;
        try
        {
            while (true)
            {
                if (!File.Exists(path)) return login;
                string? token, plan, accountId;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var doc = JsonDocument.Parse(stream))
                {
                    var data = doc.RootElement.GetObject(claude ? "claudeAiOauth" : "tokens");
                    token = data?.GetString(claude ? "accessToken" : "access_token");
                    plan = claude ? data?.GetString("subscriptionType") : null;
                    accountId = claude ? null : data?.GetString("account_id");
                }
                if (string.IsNullOrEmpty(token) || token == rejected) return login;
                if (!ValidHeader(token) || (!string.IsNullOrEmpty(accountId) && !ValidHeader(accountId)))
                    return UsageSnapshot.Failed(Ui.InvalidLogin);

                using var request = new HttpRequestMessage(HttpMethod.Get, claude ? ClaudeUsageUrl : CodexUsageUrl);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (claude) request.Headers.Add("anthropic-beta", "oauth-2025-04-20");
                else if (!string.IsNullOrEmpty(accountId)) request.Headers.Add("chatgpt-account-id", accountId);

                var client = httpClientFactory.CreateClient("usage");
                using var response = await client.SendAsync(request, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    // Retry once only if the client refreshed the token during our request.
                    if (rejected is not null) return login;
                    rejected = token;
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.Forbidden)
                    return UsageSnapshot.Failed(Ui.UsageDenied);
                if (!response.IsSuccessStatusCode)
                    return UsageSnapshot.Failed(string.Format(Ui.UsageHttpError, (int)response.StatusCode));

                using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                return claude
                    ? ParseClaude(body.RootElement, plan) with { Email = ReadClaudeAccount() }
                    : ParseCodex(body.RootElement);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return UsageSnapshot.Failed(Ui.UsageUnavailable);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException
                                      or InvalidOperationException or FormatException or ArgumentOutOfRangeException)
        {
            return UsageSnapshot.Failed(Ui.UsageUnreadable);
        }
    }

    private static bool ValidHeader(string value) =>
        value.Length <= 16384 && value.All(c => char.IsAsciiLetterOrDigit(c) || "-._~+/=".Contains(c));

    private string? ReadClaudeAccount()
    {
        try
        {
            using var file = File.OpenRead(config.ClaudeAccountPath);
            using var doc = JsonDocument.Parse(file);
            return doc.RootElement.GetObject("oauthAccount")?.GetString("emailAddress");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Prefer the stable top-level fields such as five_hour and seven_day over the newer limits array.
    /// </summary>
    internal static UsageSnapshot ParseClaude(JsonElement root, string? plan)
    {
        var session = Bucket(root, "five_hour", Ui.CurrentSession);
        var windows = new List<LimitRow>();
        foreach (var (key, label) in new[]
                 {
                     ("seven_day", Ui.WeeklyAll),
                     ("seven_day_opus", string.Format(Ui.WeeklyModel, "Opus")),
                     ("seven_day_sonnet", string.Format(Ui.WeeklyModel, "Sonnet")),
                     ("seven_day_oauth_apps", string.Format(Ui.WeeklyModel, "OAuth apps")),
                     ("seven_day_cowork", string.Format(Ui.WeeklyModel, "Cowork")),
                     ("seven_day_omelette", string.Format(Ui.WeeklyModel, "Omelette")),
                 })
        {
            if (Bucket(root, key, label) is { } row) windows.Add(row);
        }

        ExtraUsage? extra = null;
        if (root.GetObject("extra_usage") is { } eu &&
            eu.TryGetProperty("is_enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True)
        {
            extra = new ExtraUsage(
                Text(eu, "monthly_limit"),
                Text(eu, "used_credits"),
                Number(eu, "utilization"));
        }

        return new UsageSnapshot
        {
            Ok = true,
            CurrentSession = session,
            Windows = windows,
            Extra = extra,
            FetchedAt = DateTimeOffset.UtcNow,
            Source = "Claude Code",
            Plan = plan,
        };
    }

    internal static UsageSnapshot ParseCodex(JsonElement root)
    {
        var rateLimit = root.GetObject("rate_limit");
        var primary = rateLimit?.GetObject("primary_window");
        var secondary = rateLimit?.GetObject("secondary_window");

        // Show the shorter of the two Codex windows in the same position as the Claude session limit.
        LimitRow? current = null;
        var windows = new List<LimitRow>();
        if (secondary is { } sec)
        {
            current = Window(sec, WindowLabel(sec));
            if (primary is { } pri && Window(pri, WindowLabel(pri)) is { } row) windows.Add(row);
        }
        else if (primary is { } pri2 && Window(pri2, WindowLabel(pri2)) is { } row2)
        {
            windows.Add(row2);
        }

        if (root.TryGetProperty("additional_rate_limits", out var additional) &&
            additional.ValueKind == JsonValueKind.Array)
        {
            foreach (var extra in additional.EnumerateArray())
            {
                var node = extra.GetObject("rate_limit")?.GetObject("primary_window");
                if (node is { } n && Window(n, extra.GetString("limit_name") ?? Ui.ExtraLimit) is { } row)
                    windows.Add(row);
            }
        }

        ExtraUsage? credits = null;
        if (root.GetObject("credits") is { } c &&
            c.TryGetProperty("has_credits", out var has) && has.ValueKind == JsonValueKind.True)
        {
            credits = new ExtraUsage(null, c.GetString("balance"), null);
        }

        return new UsageSnapshot
        {
            Ok = true,
            CurrentSession = current,
            Windows = windows,
            Extra = credits,
            FetchedAt = DateTimeOffset.UtcNow,
            Source = "Codex",
            Plan = root.GetString("plan_type"),
            Email = root.GetString("email"),
            LimitReached = rateLimit?.TryGetProperty("limit_reached", out var reached) == true &&
                           reached.ValueKind == JsonValueKind.True,
        };
    }

    private static LimitRow? Bucket(JsonElement root, string key, string label)
    {
        if (root.GetObject(key) is not { } node) return null;
        var percent = Number(node, "utilization");
        var resets = Claude.ClaudeTranscript.ParseTimestamp(node.GetString("resets_at"));
        if (percent is null && resets is null) return null;
        return new LimitRow(label, percent ?? 0, resets);
    }

    private static LimitRow? Window(JsonElement node, string label)
    {
        var percent = Number(node, "used_percent");
        if (percent is null) return null;
        var resetAt = node.TryGetProperty("reset_at", out var r) && r.TryGetInt64(out var epoch)
            ? DateTimeOffset.FromUnixTimeSeconds(epoch)
            : (DateTimeOffset?)null;
        return new LimitRow(label, percent.Value, resetAt);
    }

    internal static string WindowLabel(JsonElement node)
    {
        var minutes = (int)Math.Round((Number(node, "limit_window_seconds") ?? 0) / 60);
        if (minutes >= 10080)
            return minutes > 10080 ? string.Format(Ui.Weeks, Math.Round(minutes / 10080.0)) : Ui.Weekly;
        if (minutes >= 1440) return string.Format(Ui.Days, Math.Round(minutes / 1440.0));
        return string.Format(Ui.Hours, Math.Round(minutes / 60.0));
    }

    private static double? Number(JsonElement node, string property)
        => node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static string? Text(JsonElement node, string property)
    {
        if (!node.TryGetProperty(property, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }
}
