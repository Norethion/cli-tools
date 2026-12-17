using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Forms;
using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Config;
using CliTools.Core.Maintenance;
using CliTools.Core.Sync;
using CliTools.Core.Usage;
using CliTools.Web.Endpoints;
using CliTools.Web.Logging;
using Microsoft.AspNetCore.Connections;
using Microsoft.Win32;
using CliTools.Core.Localization;

namespace CliTools.Web;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            Run(ConfigLoader.Load(), args.Contains("--startup"));
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, Ui.StartupFailed, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void Run(AppConfig config, bool startup)
    {
        using var reopen = new EventWaitHandle(false, EventResetMode.AutoReset,
            $"CliTools.Open.{new Uri(config.ListenUrl).Port}",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out var first);
        if (!first)
        {
            if (!startup) reopen.Set();
            return;
        }

        var session = new LocalSession();
        using var app = Start(config, session);
        var language = app.Services.GetRequiredService<LanguagePreference>();
        language.Apply();
        var address = app.Urls.Single();

        void OpenPanel()
        {
            language.Apply();
            startup = false;
            try
            {
                var link = $"{address}/#{session.NewTicket()}";
                Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
            }
            catch (Win32Exception)
            {
                MessageBox.Show(Ui.BrowserError, "CliTools");
            }
        }

        using var menu = new ContextMenuStrip();
        var open = menu.Items.Add(Ui.OpenDashboard, null, (_, _) => OpenPanel());
        var installed = string.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Norethion\CliTools",
            "Executable", null) as string, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        var startupOption = installed ? StartupOption() : null;
        if (startupOption is not null) menu.Items.Add(startupOption);
        var languageMenu = new ToolStripMenuItem(Ui.Language);
        var turkish = new ToolStripMenuItem("Türkçe", null, (_, _) => SetLanguage("tr"));
        var english = new ToolStripMenuItem("English", null, (_, _) => SetLanguage("en"));
        languageMenu.DropDownItems.AddRange([turkish, english]);
        menu.Items.Add(languageMenu);
        var exit = menu.Items.Add(Ui.Exit, null, (_, _) => Application.ExitThread());
        menu.Opening += (_, _) =>
        {
            language.Apply();
            open.Text = Ui.OpenDashboard;
            if (startupOption is not null) startupOption.Text = Ui.StartWithWindows;
            languageMenu.Text = Ui.Language;
            turkish.Checked = LanguagePreference.Code == "tr";
            english.Checked = LanguagePreference.Code == "en";
            exit.Text = Ui.Exit;
        };

        void SetLanguage(string code)
        {
            if (!language.Save(code)) MessageBox.Show(Ui.SaveLanguageError, "CliTools");
            language.Apply();
        }

        using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using var tray = new NotifyIcon { Icon = icon, Text = $"CliTools · {address}", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => OpenPanel();
        using var ui = new WindowsFormsSynchronizationContext();
        var listener = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) => ui.Post(_ => OpenPanel(), null), null, -1, false);
        using var timer = new System.Windows.Forms.Timer { Interval = 1500 };
        var updates = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CliTools", "updates");
        WindowsUpdate? pending = null;
        timer.Tick += async (_, _) =>
        {
            timer.Interval = (int)TimeSpan.FromDays(1).TotalMilliseconds;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                    { MaxResponseContentBufferSize = 1024 * 1024 };
                var version = typeof(Program).Assembly.GetName().Version!;
                client.DefaultRequestHeaders.UserAgent.ParseAdd($"CliTools/{version}");
                pending = await WindowsUpdate.DownloadAsync(client, version, updates, timeout.Token);
                if (pending is null) return;
                timer.Stop();
                // Wait for exit if the user opened the dashboard to avoid interrupting their work.
                if (startup) Application.ExitThread();
                else
                {
                    language.Apply();
                    tray.ShowBalloonTip(8000, "CliTools", string.Format(Ui.UpdateReady, pending.Version), ToolTipIcon.Info);
                }
            }
            catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException
                                          or OperationCanceledException or JsonException)
            {
                // Keep the dashboard running offline and retry the next day.
            }
        };
#if OFFICIAL_RELEASE
        using var identity = WindowsIdentity.GetCurrent();
        if (installed && !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) timer.Start();
#endif
        if (!startup) OpenPanel();
        Application.Run();
        listener.Unregister(null);
        app.StopAsync().GetAwaiter().GetResult();
        try
        {
            pending?.Install(updates, restartInTray: startup);
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            language.Apply();
            MessageBox.Show(Ui.UpdateError, "CliTools");
        }
    }

    private static ToolStripMenuItem StartupOption()
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        var item = new ToolStripMenuItem(Ui.StartWithWindows) { CheckOnClick = true };
        using var key = Registry.CurrentUser.OpenSubKey(run);
        item.Checked = key?.GetValue("CliTools") is string;
        item.Click += (_, _) =>
        {
            try
            {
                using var writable = Registry.CurrentUser.CreateSubKey(run);
                if (item.Checked) writable.SetValue("CliTools", $"\"{Application.ExecutablePath}\" --startup");
                else writable.DeleteValue("CliTools", throwOnMissingValue: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                item.Checked = !item.Checked;
                MessageBox.Show(Ui.StartupSettingError, "CliTools");
            }
        };
        return item;
    }

    internal static WebApplication Start(AppConfig config, LocalSession session)
    {
        var address = new UriBuilder(config.ListenUrl);
        while (true)
        {
            var app = Build(config, session, address.Uri.GetLeftPart(UriPartial.Authority));
            try
            {
                app.Start();
                return app;
            }
            catch (IOException e) when (e.InnerException is AddressInUseException && address.Port < 65535)
            {
                ((IDisposable)app).Dispose();
                address.Port++;
            }
            catch
            {
                ((IDisposable)app).Dispose();
                throw;
            }
        }
    }

    private static WebApplication Build(AppConfig config, LocalSession session, string address)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production
        });
        // Prevent additional Kestrel endpoints from bypassing the loopback restriction.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.WebHost.UseUrls(address);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(config.DataDir, "logs")));

        builder.Services.AddSingleton(config);
        builder.Services.AddSingleton<CodexStateDb>();
        builder.Services.AddSingleton<ClaudeStore>();
        builder.Services.AddSingleton<CodexStore>();
        builder.Services.AddSingleton<CacheService>();
        builder.Services.AddSingleton<PluginService>();
        builder.Services.AddSingleton<CodexPluginService>();
        builder.Services.AddSingleton<CodexWriter>();
        builder.Services.AddSingleton<ClaudeWriter>();
        builder.Services.AddSingleton<SyncService>();
        builder.Services.AddSingleton<ChatDeleter>();
        builder.Services.AddSingleton<UsageService>();
        builder.Services.AddSingleton<ClaudeLogin>();
        builder.Services.AddSingleton(new LanguagePreference(config));

        builder.Services.AddHttpClient("usage", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                client.MaxResponseContentBufferSize = 1024 * 1024;
            })
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        var app = builder.Build();
        var language = app.Services.GetRequiredService<LanguagePreference>();
        app.Use((http, next) =>
        {
            language.Apply();
            http.Response.Headers.ContentLanguage = LanguagePreference.Code;
            return next(http);
        });
        session.Protect(app, new Uri(config.ListenUrl).Host);
        app.MapDashboardEndpoints();
        return app;
    }
}
