using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetEngineerPro.AI;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Database;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Discovery;
using NetEngineerPro.Infrastructure.Ssh;
using NetEngineerPro.Monitoring;
using NetEngineerPro.Reporting;
using NetEngineerPro.Security;
using NetEngineerPro.Simulation;
using NetEngineerPro.Topology;
using NetEngineerPro.Vendors.Aruba;
using NetEngineerPro.Vendors.Cisco;
using NetEngineerPro.Vendors.Huawei;
using NetEngineerPro.Vendors.Netgear;
using Serilog;

namespace NetEngineerPro.Infrastructure;

/// <summary>Dependency-injection composition shared by the desktop application and the Windows service.</summary>
public static class Composition
{
    /// <summary>Fixed start of the demonstration network's clock so simulated uptimes/counters stay consistent across restarts.</summary>
    public static readonly DateTime SimulationEpochUtc = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    public static IServiceCollection AddNetEngineerPro(this IServiceCollection s, AppConfiguration cfg, string schedulerMode)
    {
        s.AddSingleton(cfg);
        s.AddSingleton(new DbContextFactory(cfg.DatabaseProvider, cfg.EffectiveConnectionString));
        s.AddSingleton<INetworkStore, EfNetworkStore>();
        s.AddSingleton<ICredentialProtector>(_ => CreateProtector());
        s.AddSingleton<IVendorAdapter, HuaweiAdapter>();
        s.AddSingleton<IVendorAdapter, CiscoAdapter>();
        s.AddSingleton<IVendorAdapter, ArubaAdapter>();
        s.AddSingleton<IVendorAdapter, NetgearAdapter>();
        s.AddSingleton(sp => new VendorRegistry(sp.GetServices<IVendorAdapter>()));
        s.AddSingleton(_ => new SimulatedNetwork(SimulationEpochUtc));
        s.AddSingleton<ITransportFactory>(sp => new SimulationTransportFactory(sp.GetRequiredService<SimulatedNetwork>(), new LiveTransportFactory()));
        s.AddSingleton<IPinger>(sp => new SimPinger(sp.GetRequiredService<SimulatedNetwork>(), new SystemPinger()));
        s.AddSingleton<StoreHostKeyStore>();
        s.AddSingleton<IHostKeyStore>(sp => sp.GetRequiredService<StoreHostKeyStore>());
        s.AddSingleton<DeviceConnector>();
        s.AddSingleton<IDeviceConnector>(sp => sp.GetRequiredService<DeviceConnector>());
        s.AddSingleton(sp => LoadThresholds(sp.GetRequiredService<INetworkStore>()));
        s.AddSingleton(sp => new DiagnosticEngine(sp.GetRequiredService<DiagnosticThresholds>()));
        s.AddSingleton<OuiRegistry>();
        s.AddSingleton<IOuiLookup>(sp => sp.GetRequiredService<OuiRegistry>());
        s.AddSingleton(sp =>
        {
            var oui = sp.GetRequiredService<OuiRegistry>();
            return new PollingEngine(sp.GetRequiredService<INetworkStore>(), sp.GetRequiredService<IDeviceConnector>(), sp.GetRequiredService<IPinger>()) { OuiLookup = oui.Lookup };
        });
        s.AddSingleton<ChannelNotificationSink>();
        s.AddSingleton<INotificationSink>(sp => sp.GetRequiredService<ChannelNotificationSink>());
        s.AddSingleton(sp => new AlarmEngine(sp.GetRequiredService<INetworkStore>(), sp.GetRequiredService<DiagnosticThresholds>(), sp.GetServices<INotificationSink>()));
        s.AddSingleton(sp => new ConfigBackupService(sp.GetRequiredService<INetworkStore>(), sp.GetRequiredService<IDeviceConnector>(), sp.GetRequiredService<ICredentialProtector>(), sp.GetRequiredService<AlarmEngine>()));
        s.AddSingleton<ChangeService>();
        s.AddSingleton<HealthScanner>();
        s.AddSingleton(sp => new MonitoringScheduler(sp.GetRequiredService<INetworkStore>(), sp.GetRequiredService<PollingEngine>(), sp.GetRequiredService<AlarmEngine>(),
            sp.GetRequiredService<ConfigBackupService>(), sp.GetRequiredService<HealthScanner>(), sp.GetRequiredService<VendorRegistry>()) { Mode = schedulerMode });
        s.AddSingleton(sp => new DiscoveryService(sp.GetRequiredService<INetworkStore>(), sp.GetRequiredService<ITransportFactory>(), sp.GetRequiredService<IPinger>(), sp.GetRequiredService<VendorRegistry>(), sp.GetRequiredService<DeviceConnector>().ToSnmp));
        s.AddSingleton(sp => new EndpointLocator(sp.GetRequiredService<INetworkStore>(), sp.GetRequiredService<IOuiLookup>()));
        s.AddSingleton<DiagnosePortWorkflow>();
        s.AddSingleton<ReportBuilder>();
        s.AddSingleton<TopologyBuilder>();
        s.AddSingleton<PathFinder>();
        s.AddSingleton(sp => new NetEngineerAssistant(sp.GetRequiredService<INetworkStore>(), sp.GetRequiredService<DiagnosticEngine>(), sp.GetRequiredService<ICredentialProtector>()));
        s.AddSingleton<DemoProjectFactory>();
        return s;
    }

    /// <summary>DPAPI on Windows. On other platforms (developer machines only) an AES key file in the data folder is used.</summary>
    public static ICredentialProtector CreateProtector()
    {
        if (OperatingSystem.IsWindows()) return new DpapiProtector(machineScope: true);
        var keyFile = Path.Combine(AppPaths.DataDir, "dev-key.bin");
        if (!File.Exists(keyFile)) File.WriteAllBytes(keyFile, RandomNumberGenerator.GetBytes(32));
        return new AesGcmProtector(File.ReadAllBytes(keyFile));
    }

    static DiagnosticThresholds LoadThresholds(INetworkStore store)
    {
        try
        {
            var json = store.GetSettingAsync("thresholds").GetAwaiter().GetResult();
            if (!string.IsNullOrEmpty(json)) return JsonSerializer.Deserialize<DiagnosticThresholds>(json) ?? new();
        }
        catch (Exception e) { Log.Warning(e, "Thresholds could not be loaded; defaults used"); }
        return new();
    }

    public static async Task InitializeDatabaseAsync(IServiceProvider sp)
    {
        if (sp.GetRequiredService<AppConfiguration>().DatabaseProvider == "sqlite" && AppBackupService.ApplyPendingRestore()) Log.Information("Pending database restore applied");
        await DatabaseInitializer.InitializeAsync(sp.GetRequiredService<DbContextFactory>()).ConfigureAwait(false);
        var oui = Path.Combine(AppPaths.DataDir, "oui.csv");
        if (File.Exists(oui)) sp.GetRequiredService<OuiRegistry>().Load(oui);
    }
}

/// <summary>Creates the built-in demonstration project (spec §45): simulated Huawei, Cisco, Aruba and NETGEAR switches with history.</summary>
public sealed class DemoProjectFactory
{
    readonly INetworkStore _store;
    readonly ICredentialProtector _protector;
    readonly DiscoveryService _discovery;
    readonly PollingEngine _poller;
    readonly SimulatedNetwork _net;
    readonly AlarmEngine _alarms;
    readonly HealthScanner _scanner;
    public const string DemoName = "Demo network (simulated)";

    public DemoProjectFactory(INetworkStore store, ICredentialProtector protector, DiscoveryService discovery, PollingEngine poller, SimulatedNetwork net, AlarmEngine alarms, HealthScanner scanner)
    {
        _store = store; _protector = protector; _discovery = discovery; _poller = poller; _net = net; _alarms = alarms; _scanner = scanner;
    }

    public async Task<NetworkProject> CreateAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var existing = (await _store.GetProjectsAsync().ConfigureAwait(false)).FirstOrDefault(p => p.IsSimulation);
        if (existing != null) return existing;
        var project = new NetworkProject
        {
            Name = DemoName, CompanyName = "Example Organization", IsSimulation = true, Description = "Built-in simulated multi-vendor network. All data is simulated.",
            AuthorizedRanges = "198.18.0.0/15",
        };
        await _store.SaveProjectAsync(project).ConfigureAwait(false);
        var profile = new CredentialProfile
        {
            ProjectId = project.Id, Name = "Demo SNMPv3 + SSH", SnmpVersion = SnmpVersion.V3, SnmpV3User = "demo", SnmpAuth = SnmpAuthProtocol.Sha256, SnmpPriv = SnmpPrivProtocol.Aes128,
            SnmpAuthKeyProtected = _protector.Protect("simulated-auth"), SnmpPrivKeyProtected = _protector.Protect("simulated-priv"),
            SshUser = "demo", SshPasswordProtected = _protector.Protect("simulated"),
        };
        await _store.SaveCredentialProfileAsync(profile).ConfigureAwait(false);
        progress?.Report("Discovering simulated switches…");
        var items = await _discovery.DiscoverAsync(project, "198.18.10.1-2, 198.18.20.1-3, 198.18.30.1-4", new[] { profile }, new DiscoveryOptions { StartIntervalMs = 0, PingTimeoutMs = 200 }, null, ct).ConfigureAwait(false);
        var added = await _discovery.RegisterAsync(project, items).ConfigureAwait(false);
        // The offline and wrong-credential switches are registered too, so their monitoring states are demonstrated.
        foreach (var i in items.Where(i => i.Outcome is DiscoveryOutcome.NoResponse or DiscoveryOutcome.AuthenticationFailed))
        {
            var sim = _net.Find(i.Address);
            if (sim == null) continue;
            var d = new Device
            {
                ProjectId = project.Id, ManagementIp = i.Address, Hostname = sim.Hostname, Vendor = sim.Vendor, Model = sim.Model, SysDescr = sim.SysDescr, SysObjectId = sim.SysObjectId,
                CredentialProfileId = profile.Id, Origin = DataOrigin.Simulated, Site = sim.Site, Building = sim.Building, Floor = sim.Floor, Cabinet = sim.Cabinet, Role = DeviceRole.Access,
            };
            await _store.SaveDeviceAsync(d).ConfigureAwait(false);
            added.Add(d);
        }
        progress?.Report("Collecting interfaces, MAC tables and neighbors…");
        foreach (var d in added) await _poller.PollAsync(d, NetEngineerPro.Core.Vendors.CollectionScope.Full, ct).ConfigureAwait(false);
        progress?.Report("Writing simulated history…");
        await SimulationSeeder.SeedHistoryAsync(_store, _net, project.Id).ConfigureAwait(false);
        foreach (var d in await _store.GetDevicesAsync(project.Id).ConfigureAwait(false)) await _alarms.EvaluateAsync(d, ct).ConfigureAwait(false);
        await _alarms.CorrelateAsync(project.Id).ConfigureAwait(false);
        await _scanner.ScanAsync(project.Id, ct: ct).ConfigureAwait(false);
        return project;
    }
}
