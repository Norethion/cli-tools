using System.Collections;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using CliTools.Core.Localization;
using CliTools.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;

namespace CliTools.Web.Tests;

public sealed class LocalizationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("clitools-language-");
    private readonly CultureInfo _original = CultureInfo.CurrentUICulture;

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _original;
        _root.Delete(true);
    }

    [Fact]
    public void BothLanguagesHaveTheSameKeysAndPlaceholders()
    {
        static Dictionary<string, string> Read(CultureInfo culture) =>
            Ui.ResourceManager.GetResourceSet(culture, true, false)!.Cast<DictionaryEntry>()
                .ToDictionary(e => (string)e.Key, e => (string)e.Value!);

        static string[] Arguments(string text) =>
            Regex.Matches(text, @"\{[^{}]+\}").Select(m => m.Value).Order().ToArray();

        var english = Read(CultureInfo.InvariantCulture);
        var turkish = Read(CultureInfo.GetCultureInfo("tr"));
        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.Order(), turkish.Keys.Order());
        foreach (var (key, value) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), key);
            Assert.False(string.IsNullOrWhiteSpace(turkish[key]), key);
            Assert.Equal(Arguments(value), Arguments(turkish[key]));
        }
    }

    [Theory]
    [InlineData("tr-TR", "tr", "Paneli aç", "1,5 MB")]
    [InlineData("en-GB", "en", "Open dashboard", "1.5 MB")]
    [InlineData("de-DE", "en", "Open dashboard", "1.5 MB")]
    public void DefaultsToTheWindowsLanguageAndIgnoresInvalidPreferences(
        string system, string code, string label, string size)
    {
        var config = LocalSessionTests.TestConfig(_root.FullName);
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(system);
        File.WriteAllText(Path.Combine(config.ConfigDir, "language"), "invalid");
        var language = new LanguagePreference(config);
        Assert.False(language.Save("../other"));
        language.Apply();
        Assert.Equal(code, LanguagePreference.Code);
        Assert.Equal(label, Ui.OpenDashboard);
        Assert.Equal(size, Html.FormatKb(1536));
        var date = new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero);
        var expected = CultureInfo.GetCultureInfo(code == "tr" ? "tr-TR" : "en-US");
        Assert.Equal(date.ToLocalTime().ToString("g", expected), Html.FormatDate(date));
        Assert.Contains("width:33.5%", Html.Bar(33.5, "gold"));
    }

    [Theory]
    [InlineData("tr", "CliTools çalışıyor. Yeni bir panel oturumu açmak için sistem tepsisindeki CliTools simgesine çift tıklayın.")]
    [InlineData("en", "CliTools is running. Double-click its system tray icon to start a new dashboard session.")]
    public async Task ReopenMessageUsesUtf8AndTheSavedLanguage(string code, string expected)
    {
        var config = LocalSessionTests.TestConfig(_root.FullName);
        File.WriteAllText(Path.Combine(config.ConfigDir, "language"), code);
        await using var app = Program.Start(config, new LocalSession());
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        using var response = await client.GetAsync(app.Urls.Single() + "/dashboard?tab=usage");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(code, Assert.Single(response.Content.Headers.ContentLanguage));
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.Equal(expected, await response.Content.ReadAsStringAsync());
        await app.StopAsync();
    }

    [Fact]
    public async Task SwitchesDashboardAndTrayWithoutChangingFiltersOrSession()
    {
        var config = LocalSessionTests.TestConfig(_root.FullName);
        var session = new LocalSession();
        await using var app = Program.Start(config, session);
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { BaseAddress = new Uri(app.Urls.Single()) };
        var origin = client.BaseAddress.GetLeftPart(UriPartial.Authority);
        const string action = "/dashboard/language?tab=chats&agent=claude&q=test&msg=stale&returnUrl=https://example.org";
        static FormUrlEncodedContent Form(string code) => new(new Dictionary<string, string> { ["language"] = code });

        client.DefaultRequestHeaders.Add("Origin", origin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(action, Form("en"))).StatusCode);
        client.DefaultRequestHeaders.Add("X-CliTools-Ticket", session.NewTicket());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/open", null)).StatusCode);
        client.DefaultRequestHeaders.Clear();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(action, Form("tr"))).StatusCode);
        client.DefaultRequestHeaders.Add("Origin", origin);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(action, Form("fr"))).StatusCode);
        Assert.False(File.Exists(Path.Combine(config.ConfigDir, "language")));

        var language = app.Services.GetRequiredService<LanguagePreference>();
        foreach (var code in new[] { "en", "tr" })
        {
            using var response = await client.PostAsync(action, Form(code));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/dashboard?tab=chats&agent=claude&q=test", response.Headers.Location!.ToString());
            language.Apply();
            var tr = code == "tr";
            Assert.Equal(tr ? "Windows açılışında başlat" : "Start with Windows", Ui.StartWithWindows);
            var tabs = new (string Key, string English, string Turkish)[]
            {
                ("chats", "Search projects or sessions", "proje veya oturum ara"),
                ("sync", "Refresh preview", "Önizlemeyi yenile"),
                ("usage", "Sign in to Claude Code", "Claude Code oturumu gerekli"),
                ("plugins", "No plugins found", "Eklenti bulunamadı"),
                ("cache", "Cache folders", "Önbellek klasörleri")
            };
            foreach (var (key, english, turkish) in tabs)
            {
                using var page = await client.GetAsync("/dashboard?tab=" + key);
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.Equal(code, Assert.Single(page.Content.Headers.ContentLanguage));
                var html = await page.Content.ReadAsStringAsync();
                Assert.Contains($"<html lang=\"{code}\">", html);
                Assert.Contains(tr ? turkish : english, html);
                Assert.Contains(tr ? "Vazgeç" : "Cancel", html);
                Assert.DoesNotContain("{Ui.", html);
            }
            var preview = await client.GetStringAsync("/dashboard/sync/preview");
            Assert.Contains(tr ? "Eşitleme yapılamıyor" : "Cannot sync", preview);
            Assert.Contains(tr ? "Claude oturum dizini" : "Claude session directory", preview);
        }
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        new LanguagePreference(config).Apply();
        Assert.Equal("tr", LanguagePreference.Code);
        Assert.True(language.Save("en"));
        Assert.Contains("<html lang=\"en\">", await client.GetStringAsync("/"));
        await app.StopAsync();
    }
}
