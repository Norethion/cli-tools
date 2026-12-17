using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;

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
            ? "Claude Code oturumu gerekli. Aynı Windows hesabındaki VS Code eklentisinden giriş yapıp Yenile’ye basabilirsiniz."
            : "Codex oturumu gerekli. Codex hesabınıza giriş yapıp Yenile’ye basın.") with { NeedsLogin = true };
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
                    return UsageSnapshot.Failed("Oturum bilgisi geçersiz.");

                using var request = new HttpRequestMessage(HttpMethod.Get, claude ? ClaudeUsageUrl : CodexUsageUrl);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (claude) request.Headers.Add("anthropic-beta", "oauth-2025-04-20");
                else if (!string.IsNullOrEmpty(accountId)) request.Headers.Add("chatgpt-account-id", accountId);

                var client = httpClientFactory.CreateClient("usage");
                using var response = await client.SendAsync(request, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    // İstemci isteğimiz sırasında oturumu yenilediyse yalnızca yeni anahtarla bir kez dene.
                    if (rejected is not null) return login;
                    rejected = token;
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.Forbidden)
                    return UsageSnapshot.Failed("Sağlayıcı bu hesapla limit sorgusuna izin vermedi.");
                if (!response.IsSuccessStatusCode)
                    return UsageSnapshot.Failed($"Limit sorgusu başarısız oldu (HTTP {(int)response.StatusCode}).");

                using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                return claude
                    ? ParseClaude(body.RootElement, plan) with { Email = ReadClaudeAccount() }
                    : ParseCodex(body.RootElement);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return UsageSnapshot.Failed("Sağlayıcıya ulaşılamadı. Tekrar deneyin.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException
                                      or InvalidOperationException or FormatException or ArgumentOutOfRangeException)
        {
            return UsageSnapshot.Failed("Oturum veya kullanım bilgisi okunamadı.");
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
            Source = "Claude Code",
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
