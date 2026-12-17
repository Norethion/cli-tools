using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Usage;

/// <summary>
/// Abonelik limitleri, her iki CLI'in kendi sakladigi token ile.
///
/// claude.ai web arayuzu CloudFlare bot korumasi arkasinda; eskiden bu yuzden
/// bir Chrome eklentisi gerekiyordu. Ama iki CLI'in konustugu API host'lari
/// duz bearer token kabul ediyor, yani ayni sorulari buradan da sorabiliyoruz.
/// Token okunur, asla diske yazilmaz.
/// </summary>
public sealed class UsageService(AppConfig config, IHttpClientFactory httpClientFactory)
{
    private const string ClaudeUsageUrl = "https://api.anthropic.com/api/oauth/usage";
    private const string CodexUsageUrl = "https://chatgpt.com/backend-api/wham/usage";

    public async Task<IReadOnlyDictionary<AgentKind, UsageSnapshot>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<AgentKind, UsageSnapshot>
        {
            [AgentKind.Claude] = await GetAsync(AgentKind.Claude, cancellationToken),
            [AgentKind.Codex] = await GetAsync(AgentKind.Codex, cancellationToken),
        };
        return result;
    }

    /// <summary>Her sekme acilisinda ve manuel yenilemede guncel limitleri ceker.</summary>
    public Task<UsageSnapshot> GetAsync(AgentKind agent, CancellationToken cancellationToken = default)
        => agent == AgentKind.Codex
            ? FetchCodexAsync(cancellationToken)
            : FetchClaudeAsync(cancellationToken);

    private async Task<UsageSnapshot> FetchClaudeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(config.ClaudeCredentialsPath))
            return UsageSnapshot.Failed($"{config.ClaudeCredentialsPath} yok - `claude` ile giris yap");

        string? token, plan;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(config.ClaudeCredentialsPath));
            var oauth = doc.RootElement.GetObject("claudeAiOauth");
            token = oauth?.GetString("accessToken");
            plan = oauth?.GetString("subscriptionType");
        }
        // UnauthorizedAccessException IOException'dan turemiyor; filtrede
        // olmayinca cagriya kadar cikip arka plan isini dusuruyordu.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return UsageSnapshot.Failed($"credentials okunamadi: {e.Message}");
        }
        if (string.IsNullOrEmpty(token))
            return UsageSnapshot.Failed("accessToken yok - `claude` ile giris yap");

        using var request = new HttpRequestMessage(HttpMethod.Get, ClaudeUsageUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("anthropic-beta", "oauth-2025-04-20");

        var (root, error) = await SendAsync(request, "claude", cancellationToken);
        if (error is not null) return UsageSnapshot.Failed(error);

        return ParseClaude(root!.Value, plan) with { Email = ReadClaudeAccount() };
    }

    /// <summary>
    /// Oturum acilan Claude hesabi. Kullanim endpoint'i hesap bilgisi
    /// dondurmedigi icin (Codex'inki donduruyor) ~/.claude.json'daki
    /// oauthAccount kaydindan okunuyor. Okunamazsa panel plan ve kaynagi
    /// gostermeye devam eder.
    /// </summary>
    private string? ReadClaudeAccount()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(config.ClaudeAccountPath));
            return doc.RootElement.GetObject("oauthAccount")?.GetString("emailAddress");
        }
        catch (Exception e) when (e is JsonException or IOException
                                      or FileNotFoundException or DirectoryNotFoundException
                                      or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<UsageSnapshot> FetchCodexAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(config.CodexAuthPath))
            return UsageSnapshot.Failed($"{config.CodexAuthPath} yok - `codex login` calistir");

        string? access, accountId;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(config.CodexAuthPath));
            var tokens = doc.RootElement.GetObject("tokens");
            access = tokens?.GetString("access_token");
            accountId = tokens?.GetString("account_id");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return UsageSnapshot.Failed($"auth.json okunamadi: {e.Message}");
        }
        if (string.IsNullOrEmpty(access))
            return UsageSnapshot.Failed("access_token yok - `codex login` calistir");

        using var request = new HttpRequestMessage(HttpMethod.Get, CodexUsageUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        if (!string.IsNullOrEmpty(accountId)) request.Headers.Add("chatgpt-account-id", accountId);

        var (root, error) = await SendAsync(request, "codex", cancellationToken);
        if (error is not null) return UsageSnapshot.Failed(error);

        return ParseCodex(root!.Value);
    }

    private async Task<(JsonElement? Root, string? Error)> SendAsync(
        HttpRequestMessage request, string agent, CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient("usage");
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return (null, $"Token suresi dolmus - bir `{agent}` komutu calistir, CLI yeniler");
            if (!response.IsSuccessStatusCode)
                return (null, $"HTTP {(int)response.StatusCode}");

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return (JsonDocument.Parse(body).RootElement.Clone(), null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (null, $"{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Cevapta hem duz anahtarlar (five_hour, seven_day...) hem yeni `limits`
    /// dizisi var. Duz olanlar daha kararli, onlari okuyoruz.
    /// </summary>
    internal static UsageSnapshot ParseClaude(JsonElement root, string? plan)
    {
        var session = Bucket(root, "five_hour", "Current session");
        var windows = new List<LimitRow>();
        foreach (var (key, label) in new[]
                 {
                     ("seven_day", "Haftalık · tümü"),
                     ("seven_day_opus", "Haftalık · Opus"),
                     ("seven_day_sonnet", "Haftalık · Sonnet"),
                     ("seven_day_oauth_apps", "Haftalık · OAuth apps"),
                     ("seven_day_cowork", "Haftalık · Cowork"),
                     ("seven_day_omelette", "Haftalık · Omelette"),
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
            Source = "claude CLI token",
            Plan = plan,
        };
    }

    internal static UsageSnapshot ParseCodex(JsonElement root)
    {
        var rateLimit = root.GetObject("rate_limit");
        var primary = rateLimit?.GetObject("primary_window");
        var secondary = rateLimit?.GetObject("secondary_window");

        // Codex bir ya da iki kayan pencere bildiriyor. Kisa olan Claude'un
        // "current session" satirina karsilik geliyor, onu yukari aliyoruz.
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
                if (node is { } n && Window(n, extra.GetString("limit_name") ?? "ek limit") is { } row)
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
            Source = "codex CLI token",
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
            return minutes > 10080 ? $"{Math.Round(minutes / 10080.0)} haftalık" : "Haftalık";
        if (minutes >= 1440) return $"{Math.Round(minutes / 1440.0)} günlük";
        return $"{Math.Round(minutes / 60.0)} saatlik";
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
