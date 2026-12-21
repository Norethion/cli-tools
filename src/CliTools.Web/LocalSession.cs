using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using CliTools.Core.Config;
using CliTools.Core.Localization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;

namespace CliTools.Web;

internal sealed class LocalSession
{
    private sealed record Ticket(string Value, DateTimeOffset Expires);
    private Ticket? _ticket;
    private int _activeRequests;
    private long _lastActivity;

    internal static void Configure(IServiceCollection services, AppConfig config)
    {
        // Keep the same protection scope across upgrades and fallback ports.
        services.AddDataProtection()
            .SetApplicationName($"CliTools.Dashboard:{config.ListenUrl}")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(config.DataDir, "session-keys")))
            .ProtectKeysWithDpapi();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "CliTools.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/dashboard";
            options.ExpireTimeSpan = TimeSpan.FromDays(30);
            options.SlidingExpiration = false;
        });
    }

    internal TimeSpan DashboardIdle
    {
        get
        {
            if (Volatile.Read(ref _activeRequests) != 0) return TimeSpan.Zero;
            var last = Volatile.Read(ref _lastActivity);
            return last == 0 ? TimeSpan.MaxValue : Stopwatch.GetElapsedTime(last);
        }
    }

    public string NewTicket()
    {
        Volatile.Write(ref _lastActivity, Stopwatch.GetTimestamp());
        var ticket = new Ticket(RandomNumberGenerator.GetHexString(64), DateTimeOffset.UtcNow.AddMinutes(1));
        Interlocked.Exchange(ref _ticket, ticket);
        return ticket.Value;
    }

    public void Protect(WebApplication app, string host)
    {
        app.UseAuthentication();
        app.Use(async (http, next) =>
        {
            var request = http.Request;
            var headers = http.Response.Headers;
            headers.CacheControl = "no-store";
            headers["Referrer-Policy"] = "same-origin";
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; script-src 'unsafe-inline'; style-src 'unsafe-inline'; " +
                                            "frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

            if (http.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip) ||
                !string.Equals(request.Host.Host, host, StringComparison.OrdinalIgnoreCase) ||
                (request.Host.Port ?? 80) != http.Connection.LocalPort)
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            // Browsers supply the Origin header, including the source port, for form submissions.
            if (!HttpMethods.IsGet(request.Method) &&
                !string.Equals(request.Headers.Origin.ToString(), $"http://{request.Host}", StringComparison.OrdinalIgnoreCase))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (!request.Path.StartsWithSegments("/dashboard"))
            {
                await next(http);
                return;
            }
            if (http.User.Identity?.IsAuthenticated != true)
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                http.Response.ContentType = "text/plain; charset=utf-8";
                await http.Response.WriteAsync(Ui.Reopen);
                return;
            }
            Interlocked.Increment(ref _activeRequests);
            try { await next(http); }
            finally
            {
                Volatile.Write(ref _lastActivity, Stopwatch.GetTimestamp());
                Interlocked.Decrement(ref _activeRequests);
            }
        });

        app.MapGet("/", () => Results.Content(LaunchPage, "text/html; charset=utf-8"));
        app.MapPost("/open", async (HttpContext http) =>
        {
            var ticket = Volatile.Read(ref _ticket);
            if (ticket is null || ticket.Expires <= DateTimeOffset.UtcNow ||
                http.Request.Headers["X-CliTools-Ticket"].ToString() != ticket.Value ||
                Interlocked.CompareExchange(ref _ticket, null, ticket) != ticket)
                return Results.Unauthorized();

            var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignInAsync(new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
            return Results.NoContent();
        });
    }

    // The URL fragment stays out of HTTP requests, server logs and redirect targets.
    private static string LaunchPage => $$"""
        <!doctype html><html lang="{{LanguagePreference.Code}}"><meta charset="utf-8"><title>CliTools</title>
        <p>{{Endpoints.Html.E(Ui.LaunchHint)}}</p>
        <script>
        const ticket = location.hash.slice(1);
        history.replaceState(null, "", "/");
        if (ticket) fetch("/open", { method: "POST", headers: { "X-CliTools-Ticket": ticket } })
          .then(r => { if (r.ok) location.replace("/dashboard"); });
        </script></html>
        """;
}
