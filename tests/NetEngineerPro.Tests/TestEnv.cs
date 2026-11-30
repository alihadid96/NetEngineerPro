using System.Security.Cryptography;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Diagnostics;
using NetEngineerPro.Discovery;
using NetEngineerPro.Monitoring;
using NetEngineerPro.Security;
using NetEngineerPro.Simulation;
using NetEngineerPro.Vendors.Aruba;
using NetEngineerPro.Vendors.Cisco;
using NetEngineerPro.Vendors.Huawei;
using NetEngineerPro.Vendors.Netgear;

namespace NetEngineerPro.Tests;

/// <summary>A complete in-memory application stack running against the simulated network.</summary>
public sealed class TestEnv
{
    public INetworkStore Store { get; }
    public SimulatedNetwork Net { get; } = new();
    public VendorRegistry Vendors { get; } = new(new IVendorAdapter[] { new HuaweiAdapter(), new CiscoAdapter(), new ArubaAdapter(), new NetgearAdapter() });
    public ICredentialProtector Protector { get; } = new AesGcmProtector(RandomNumberGenerator.GetBytes(32));
    public SimulationTransportFactory Transports { get; }
    public DeviceConnector Connector { get; }
    public IPinger Pinger { get; }
    public PollingEngine Poller { get; }
    public DiagnosticEngine Engine { get; } = new();
    public AlarmEngine Alarms { get; }
    public ConfigBackupService Backups { get; }
    public DiscoveryService Discovery { get; }
    public NetworkProject Project { get; } = new() { Name = "Demo", IsSimulation = true, CompanyName = "Example" };
    public CredentialProfile Profile { get; }

    public TestEnv() : this(new InMemoryNetworkStore()) { }

    public TestEnv(INetworkStore store)
    {
        Store = store;
        Transports = new SimulationTransportFactory(Net, null);
        Pinger = new SimPinger(Net, new SystemPinger());
        Connector = new DeviceConnector(Store, Transports, Protector, Vendors, new StoreHostKeyStore(Store));
        Poller = new PollingEngine(Store, Connector, Pinger) { Clock = () => Net.Clock() };
        Alarms = new AlarmEngine(Store, Engine.Thresholds, Array.Empty<INotificationSink>());
        Backups = new ConfigBackupService(Store, Connector, Protector, Alarms);
        Discovery = new DiscoveryService(Store, Transports, Pinger, Vendors, Connector.ToSnmp);
        Profile = new CredentialProfile
        {
            ProjectId = Project.Id, Name = "Demo SNMPv3 + SSH", SnmpVersion = SnmpVersion.V3, SnmpV3User = "netengineer",
            SnmpAuthKeyProtected = Protector.Protect("demo-auth-key"), SnmpPrivKeyProtected = Protector.Protect("demo-priv-key"),
            SshUser = "netengineer", SshPasswordProtected = Protector.Protect("demo-password"),
        };
        Store.SaveProjectAsync(Project).Wait();
        Store.SaveCredentialProfileAsync(Profile).Wait();
    }

    public async Task<List<Device>> DiscoverAndPollAsync(int polls = 1)
    {
        var items = await Discovery.DiscoverAsync(Project, "198.18.10.1-2, 198.18.20.1-3, 198.18.30.1-4", new[] { Profile }, new DiscoveryOptions { StartIntervalMs = 0, PingTimeoutMs = 50 }, null, CancellationToken.None);
        var devices = await Discovery.RegisterAsync(Project, items);
        for (var i = 0; i < polls; i++)
        {
            var offset = i;
            if (i > 0) Net.Clock = () => DateTime.UtcNow.AddMinutes(offset);
            foreach (var d in devices) await Poller.PollAsync(d, CollectionScope.Full);
            if (i == 0) await SimulationSeeder.SeedHistoryAsync(Store, Net, Project.Id);
        }
        return (await Store.GetDevicesAsync(Project.Id)).ToList();
    }

    public async Task<Device> AddManualAsync(string ip, Vendor vendor, string host)
    {
        var d = new Device { ProjectId = Project.Id, ManagementIp = ip, Vendor = vendor, Hostname = host, CredentialProfileId = Profile.Id, Origin = DataOrigin.Simulated };
        await Store.SaveDeviceAsync(d);
        return d;
    }

    public async Task<(Device Device, Port Port)> PortAsync(string host, string port)
    {
        var d = (await Store.GetDevicesAsync(Project.Id)).First(x => x.Hostname == host);
        var p = (await Store.GetPortsAsync(d.Id)).First(x => x.Name == port);
        return (d, p);
    }

    public DiagnosePortWorkflow Workflow => new(Store, Connector, Engine);
}

public sealed class TestUser : ICurrentUser
{
    public string Account { get; init; } = "TEST\\engineer";
    public UserRole Role { get; init; } = UserRole.NetworkEngineer;
    public bool ChangeMode { get; init; } = true;
    public bool Can(Permission p) => new WindowsCurrentUser(Account, Role) { ChangeModeEnabled = ChangeMode }.Can(p);
}
