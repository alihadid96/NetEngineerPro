using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetEngineerPro.Infrastructure;
using NetEngineerPro.Monitoring;
using Serilog;

AppLogging.Configure("service");
var cfg = AppConfiguration.Load();
try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddWindowsService(o => o.ServiceName = "NetEngineerPro");
    builder.Services.AddSerilog();
    builder.Services.AddNetEngineerPro(cfg, "service");
    builder.Services.AddHostedService<MonitoringWorker>();
    var host = builder.Build();
    await Composition.InitializeDatabaseAsync(host.Services);
    DataFolderSecurity.Apply(AppPaths.DataDir);
    await host.RunAsync();
}
catch (Exception e)
{
    Log.Fatal(e, "Monitoring service terminated unexpectedly");
    throw;
}
finally { await Log.CloseAndFlushAsync(); }

/// <summary>Background monitoring that keeps running while the desktop application is closed (spec §3, §43).</summary>
sealed class MonitoringWorker : BackgroundService
{
    readonly MonitoringScheduler _scheduler;
    public MonitoringWorker(MonitoringScheduler scheduler) { _scheduler = scheduler; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Log.Information("NetEngineer Pro monitoring service started on {Machine}", Environment.MachineName);
        // Automatic recovery: if the scheduler loop ever throws, wait and start it again.
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await _scheduler.RunAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { Log.Error(e, "Scheduler failed; restarting in 30 s"); await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
        }
        Log.Information("Monitoring service stopping");
    }
}
