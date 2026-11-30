using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using NetEngineerPro.Infrastructure;
using NetEngineerPro.Monitoring;
using NetEngineerPro.Security;
using NetEngineerPro.UI.Dialogs;
using NetEngineerPro.UI.Localization;
using NetEngineerPro.UI.Mvvm;
using Serilog;

namespace NetEngineerPro.UI;

public partial class App : Application
{
    CancellationTokenSource? _monitoring;
    public static string? SmokeFile { get; private set; }
    public static string? ShotsDir { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        var smokeIdx = Array.IndexOf(args, "--smoke");
        if (smokeIdx >= 0)
        {
            SmokeFile = args.ElementAtOrDefault(smokeIdx + 1);
            var shots = Array.IndexOf(args, "--shots");
            ShotsDir = shots >= 0 ? args.ElementAtOrDefault(shots + 1) : null;
            AppPaths.Override(Directory.CreateTempSubdirectory("nep-smoke").FullName);
            AppHost.Smoke = true;
        }
        AppLogging.Configure("app");
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Fatal(ev.ExceptionObject as Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error(ev.Exception, "Unobserved task exception"); ev.SetObserved(); };

        var splash = new SplashWindow();
        splash.Show();
        try
        {
            var cfg = AppConfiguration.Load();
            var services = new ServiceCollection().AddNetEngineerPro(cfg, "app").BuildServiceProvider();
            AppHost.Services = services;
            splash.Status("Opening database…");
            await Composition.InitializeDatabaseAsync(services);
            AppHost.User = await WindowsCurrentUser.ResolveAsync(AppHost.Store, $"{Environment.UserDomainName}\\{Environment.UserName}");
            if (AppHost.Smoke) AppHost.User.ChangeModeEnabled = true;
            var prefs = await AppHost.LoadPreferencesAsync();
            AppHost.ApplyTheme(prefs.Dark);
            Loc.Set(prefs.Language);

            var projects = await AppHost.Store.GetProjectsAsync();
            if (projects.Count == 0)
            {
                if (AppHost.Smoke)
                {
                    splash.Status("Creating demonstration network…");
                    projects.Add(await AppHost.Get<DemoProjectFactory>().CreateAsync(new Progress<string>(splash.Status)));
                }
                else
                {
                    splash.Hide();
                    var wizard = new SetupWizard();
                    if (wizard.ShowDialog() != true || wizard.CreatedProject == null) { Shutdown(); return; }
                    projects.Add(wizard.CreatedProject);
                    splash.Show();
                }
            }
            var lastId = await AppHost.Store.GetSettingAsync($"ui:lastProject:{AppHost.User.Account}");
            var project = projects.FirstOrDefault(p => p.Id.ToString() == lastId) ?? projects.First();
            await AppHost.SwitchProjectAsync(project);
            StartInAppMonitoringIfNeeded();

            var main = new MainWindow();
            MainWindow = main;
            main.Closed += (_, _) => { _monitoring?.Cancel(); Shutdown(); };
            splash.Close();
            main.Show();
            if (AppHost.Smoke) _ = SmokeRunner.RunAsync(main, SmokeFile!, ShotsDir);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Startup failed");
            splash.Close();
            if (SmokeFile != null) { File.AppendAllText(SmokeFile, $"FAIL startup: {ex}\nDONE FAIL\n"); Shutdown(2); return; }
            MessageBox.Show($"NetEngineer Pro could not start:\n\n{ex.Message}\n\nLog folder: {AppPaths.Logs}", "NetEngineer Pro", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>
    /// The Windows service performs monitoring when installed. If its heartbeat is missing (portable mode or service stopped),
    /// the desktop application monitors while it is open so the engineer still gets live data.
    /// </summary>
    void StartInAppMonitoringIfNeeded()
    {
        var hb = AppHost.Store.GetSettingAsync("heartbeat:service").GetAwaiter().GetResult();
        var serviceAlive = false;
        if (!string.IsNullOrEmpty(hb))
        {
            var st = JsonSerializer.Deserialize<SchedulerStatus>(hb);
            serviceAlive = st != null && (DateTime.UtcNow - st.HeartbeatUtc).TotalMinutes < 2;
        }
        MonitoringMode = serviceAlive ? "Windows service" : "In-app (service not running)";
        if (serviceAlive) return;
        _monitoring = new CancellationTokenSource();
        var scheduler = AppHost.Get<MonitoringScheduler>();
        _ = Task.Run(() => scheduler.RunAsync(_monitoring.Token));
    }

    public static string MonitoringMode { get; private set; } = "";

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "UI exception");
        if (SmokeFile != null) { try { File.AppendAllText(SmokeFile, $"FAIL ui-exception: {e.Exception}\n"); } catch { } }
        Toast.Error($"Unexpected error: {e.Exception.Message} (details in the log)");
        e.Handled = true;
    }
}
