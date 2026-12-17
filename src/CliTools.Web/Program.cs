using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Forms;
using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Config;
using CliTools.Core.Maintenance;
using CliTools.Core.Sync;
using CliTools.Core.Usage;
using CliTools.Web.Endpoints;
using CliTools.Web.Logging;

namespace CliTools.Web;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            Run(ConfigLoader.Load());
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "CliTools başlatılamadı", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void Run(AppConfig config)
    {
        using var reopen = new EventWaitHandle(false, EventResetMode.AutoReset,
            $"CliTools.Open.{new Uri(config.ListenUrl).Port}",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }, out var first);
        if (!first)
        {
            reopen.Set();
            return;
        }

        var session = new LocalSession();
        using var app = Build(config, session);
        app.Start();

        void OpenPanel()
        {
            try
            {
                var link = $"{config.ListenUrl}/#{session.NewTicket()}";
                Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
            }
            catch (Win32Exception)
            {
                MessageBox.Show("Varsayılan tarayıcıyı ayarlayıp paneli tekrar açın.", "CliTools");
            }
        }

        using var menu = new ContextMenuStrip();
        menu.Items.Add("Paneli aç", null, (_, _) => OpenPanel());
        menu.Items.Add("Çıkış", null, (_, _) => Application.ExitThread());
        using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using var tray = new NotifyIcon { Icon = icon, Text = "CliTools", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => OpenPanel();
        var listener = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) => OpenPanel(), null, -1, false);
        OpenPanel();
        Application.Run();
        listener.Unregister(null);
        app.StopAsync().GetAwaiter().GetResult();
    }

    internal static WebApplication Build(AppConfig config, LocalSession session)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production
        });
        // Ortamdan gelen ek Kestrel adreslerinin yerel sınırı aşmasını önle.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.WebHost.UseUrls(config.ListenUrl);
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

        builder.Services.AddHttpClient("usage", client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

        var app = builder.Build();
        session.Protect(app, new Uri(config.ListenUrl).Host);
        app.MapDashboardEndpoints();
        return app;
    }
}
