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

        var version = typeof(Program).Assembly.GetName().Version!;
        var displayVersion = $"v{version.ToString(3)}";
        var title = $"CliTools {displayVersion}";
        WindowsUpdate? pending = null;
        WindowsUpdate? installOnExit = null;
        WindowsUpdate? downloading = null;
        var percent = 0;
        var checking = false;
        var restartInTray = false;
        using var timer = new System.Windows.Forms.Timer { Interval = 1500 };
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
        menu.Items.Add(new ToolStripSeparator());
        var update = menu.Items.Add(Ui.CheckUpdates);
        var about = menu.Items.Add(Ui.About, null, (_, _) =>
            MessageBox.Show($"{title}\n{Ui.AboutDescription}\n\n{address}\n\nMIT © Norethion",
                Ui.About, MessageBoxButtons.OK, MessageBoxIcon.Information));
        menu.Items.Add(new ToolStripSeparator());
        var exit = menu.Items.Add(Ui.Exit, null, (_, _) => Exit(restart: false));
        menu.Opening += (_, _) =>
        {
            language.Apply();
            open.Text = Ui.OpenDashboard;
            if (startupOption is not null) startupOption.Text = Ui.StartWithWindows;
            languageMenu.Text = Ui.Language;
            turkish.Checked = LanguagePreference.Code == "tr";
            english.Checked = LanguagePreference.Code == "en";
            RefreshUpdateItem();
            about.Text = $"{Ui.About} · {displayVersion}";
        };

        void RefreshUpdateItem()
        {
            update.Enabled = !checking;
            if (downloading is not null)
                update.Text = percent == 100 ? Ui.VerifyingUpdate
                    : string.Format(Ui.DownloadProgress, downloading.Version, percent);
            else if (pending is not null) update.Text = string.Format(Ui.InstallUpdate, pending.Version);
            else update.Text = checking ? Ui.CheckingUpdates : Ui.CheckUpdates;
            exit.Text = pending is null ? Ui.Exit : Ui.UpdateAndExit;
        }

        void SetLanguage(string code)
        {
            if (!language.Save(code)) MessageBox.Show(Ui.SaveLanguageError, "CliTools");
            language.Apply();
        }

        using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using var tray = new NotifyIcon { Icon = icon, Text = $"{title} · {address}", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => OpenPanel();
        using var ui = new WindowsFormsSynchronizationContext();
        var listener = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) => ui.Post(_ => OpenPanel(), null), null, -1, false);
        var updates = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CliTools", "updates");
#if OFFICIAL_RELEASE
        using var identity = WindowsIdentity.GetCurrent();
        var canUpdate = installed && !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
#else
        var canUpdate = false;
#endif
        timer.Tick += async (_, _) =>
        {
            if (pending is null) await CheckForUpdates(false);
            else if (WindowsUpdate.CanInstallAutomatically(session.DashboardIdle)) Exit(restart: true);
        };
        update.Click += async (_, _) => await CheckForUpdates(true);
        if (canUpdate) timer.Start();

        void Exit(bool restart)
        {
            timer.Stop();
            installOnExit = pending;
            restartInTray = restart;
            Application.ExitThread();
        }

        async Task CheckForUpdates(bool manual)
        {
            if (checking) return;
            if (!canUpdate)
            {
                MessageBox.Show(Ui.UpdateUnavailable, title);
                return;
            }
            checking = true;
            timer.Stop();
            RefreshUpdateItem();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                    { MaxResponseContentBufferSize = 1024 * 1024 };
                client.DefaultRequestHeaders.UserAgent.ParseAdd($"CliTools/{version}");
                if (pending is null && await WindowsUpdate.CheckAsync(client, version, timeout.Token) is { } found)
                {
                    downloading = found;
                    percent = 0;
                    language.Apply();
                    RefreshUpdateItem();
                    if (manual)
                        tray.ShowBalloonTip(8000, title, string.Format(System.Globalization.CultureInfo.CurrentUICulture,
                            Ui.UpdateFound, found.Version, found.Size / 1_000_000d), ToolTipIcon.Info);
                    var progress = new Progress<int>(value =>
                    {
                        if (downloading != found) return;
                        percent = value;
                        language.Apply();
                        RefreshUpdateItem();
                    });
                    await found.DownloadAsync(client, updates, timeout.Token, progress);
                    pending = found;
                    downloading = null;
                }
                language.Apply();
                if (pending is null)
                {
                    if (manual) MessageBox.Show(Ui.AppUpToDate, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (!manual)
                {
                    tray.ShowBalloonTip(8000, title, string.Format(Ui.UpdateReady, pending.Version, WindowsUpdate.IdleMinutes),
                        ToolTipIcon.Info);
                    return;
                }
                if (MessageBox.Show(string.Format(Ui.ConfirmUpdate, pending.Version, WindowsUpdate.IdleMinutes), title,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
                    == DialogResult.Yes) Exit(restart: true);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException
                                          or OperationCanceledException or JsonException or InvalidDataException)
            {
                language.Apply();
                if (manual) MessageBox.Show(Ui.UpdateCheckFailed, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                downloading = null;
                checking = false;
                RefreshUpdateItem();
                if (installOnExit is null)
                {
                    // Once staged, only check local activity. No more GitHub requests are needed.
                    timer.Interval = (int)(pending is null ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(1)).TotalMilliseconds;
                    timer.Start();
                }
            }
        }
        if (!startup) OpenPanel();
        Application.Run();
        listener.Unregister(null);
        app.StopAsync().GetAwaiter().GetResult();
        try
        {
            installOnExit?.Install(updates, restartInTray);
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
        LocalSession.Configure(builder.Services, config);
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
