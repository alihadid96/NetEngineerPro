using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;

namespace NetEngineerPro.Core.Services;

/// <summary>Protects secrets at rest (DPAPI on Windows). Plain-text secrets are never persisted.</summary>
public interface ICredentialProtector
{
    byte[] Protect(string plaintext);
    string Unprotect(byte[] protectedData);
    byte[] ProtectBytes(byte[] data);
    byte[] UnprotectBytes(byte[] protectedData);
}

public sealed record SnmpCredentials(SnmpVersion Version, string Community, string V3User, SnmpAuthProtocol Auth, string AuthKey, SnmpPrivProtocol Priv, string PrivKey, int Port, int TimeoutMs, int Retries);
public sealed record SshCredentials(string User, string? Password, string? PrivateKeyPem, int Port, int TimeoutMs);

/// <summary>Decides whether an unknown/changed SSH host key is trusted (trust-on-first-use with mismatch blocking).</summary>
public interface IHostKeyStore
{
    /// <summary>Returns true to accept. A changed key for a known host must be rejected unless the engineer re-approves it.</summary>
    bool Verify(string host, string fingerprint, out string message);
}

public interface ITransportFactory
{
    ISnmpTransport CreateSnmp(string host, SnmpCredentials credentials);
    Task<ICliSession> OpenCliAsync(string host, SshCredentials credentials, IHostKeyStore hostKeys, CancellationToken ct);
}

/// <summary>Persistence boundary. Implemented with EF Core (SQLite / PostgreSQL / SQL Server) and in-memory for tests.</summary>
public interface INetworkStore
{
    Task<List<NetworkProject>> GetProjectsAsync();
    Task SaveProjectAsync(NetworkProject p);
    Task DeleteProjectAsync(Guid id);
    Task<List<Site>> GetSitesAsync(Guid projectId);
    Task SaveSiteAsync(Site s);

    Task<List<CredentialProfile>> GetCredentialProfilesAsync(Guid projectId);
    Task<CredentialProfile?> GetCredentialProfileAsync(Guid id);
    Task SaveCredentialProfileAsync(CredentialProfile c);
    Task DeleteCredentialProfileAsync(Guid id);

    Task<List<Device>> GetDevicesAsync(Guid projectId);
    Task<Device?> GetDeviceAsync(Guid id);
    Task SaveDeviceAsync(Device d);
    Task DeleteDeviceAsync(Guid id);

    Task<List<Port>> GetPortsAsync(Guid deviceId);
    Task<List<Port>> GetProjectPortsAsync(Guid projectId);
    /// <summary>Upserts by (DeviceId, IfIndex); ports no longer present on the device are removed.</summary>
    Task SavePortsAsync(Guid deviceId, IReadOnlyList<Port> ports);
    Task UpdatePortAsync(Port port);

    Task SaveDiscoveryTablesAsync(Guid projectId, Guid deviceId, IReadOnlyList<MacEntry>? macs, IReadOnlyList<ArpEntry>? arp, IReadOnlyList<NeighborLink>? neighbors, IReadOnlyList<Vlan>? vlans, DateTime nowUtc);
    Task<List<MacEntry>> GetMacEntriesAsync(Guid projectId, bool includeHistory = false);
    /// <summary>Inserts MAC records as given (imports and simulated history).</summary>
    Task AddMacEntriesAsync(IReadOnlyList<MacEntry> entries);
    Task<List<ArpEntry>> GetArpEntriesAsync(Guid projectId);
    Task<List<NeighborLink>> GetNeighborsAsync(Guid projectId);
    Task<List<Vlan>> GetVlansAsync(Guid deviceId);

    Task AddSamplesAsync(DeviceSample? device, IReadOnlyList<PortSample> ports);
    Task<List<PortSample>> GetPortSamplesAsync(Guid deviceId, int ifIndex, DateTime fromUtc, DateTime toUtc);
    Task<List<DeviceSample>> GetDeviceSamplesAsync(Guid deviceId, DateTime fromUtc, DateTime toUtc);
    Task AddPortEventsAsync(IReadOnlyList<PortEvent> events);
    Task<List<PortEvent>> GetPortEventsAsync(Guid deviceId, int? ifIndex, DateTime sinceUtc);

    Task AddCableTestAsync(CableTestResult r);
    Task<List<CableTestResult>> GetCableTestsAsync(Guid deviceId, int? ifIndex = null, int max = 50);

    Task<List<Alarm>> GetAlarmsAsync(Guid projectId, bool activeOnly, DateTime? sinceUtc = null);
    Task SaveAlarmAsync(Alarm a);

    Task SaveFaultsAsync(Guid projectId, IReadOnlyList<FaultRecord> faults);
    Task<List<FaultRecord>> GetFaultsAsync(Guid projectId);

    Task AddConfigBackupAsync(ConfigBackup b);
    Task<List<ConfigBackup>> GetConfigBackupsAsync(Guid deviceId);

    Task AppendAuditAsync(AuditEntry e);
    Task<List<AuditEntry>> GetAuditAsync(DateTime? fromUtc = null, DateTime? toUtc = null, string? search = null);

    Task<List<AppUser>> GetUsersAsync();
    Task SaveUserAsync(AppUser u);

    Task<string?> GetSettingAsync(string key);
    Task SetSettingAsync(string key, string value);

    Task<int> PurgeHistoryAsync(DateTime olderThanUtc);
}

/// <summary>Builds an <see cref="NetEngineerPro.Core.Vendors.AdapterContext"/> (SNMP transport + lazy SSH) for a device using its credential profile.</summary>
public interface IDeviceConnector
{
    NetEngineerPro.Core.Vendors.IVendorAdapter? AdapterFor(Device device);
    Task<NetEngineerPro.Core.Vendors.AdapterContext> CreateContextAsync(Device device, CancellationToken ct = default);
    bool HasCliCredentials(Device device);
}

/// <summary>Who is using the application and what they may do (RBAC).</summary>
public interface ICurrentUser
{
    string Account { get; }
    UserRole Role { get; }
    bool Can(Permission p);
}

public sealed record PingReply(bool Success, double? RoundTripMs, string Status);

public interface IPinger
{
    Task<PingReply> PingAsync(string host, int timeoutMs = 1000, CancellationToken ct = default);
}

/// <summary>Delivers alarm notifications (Windows notification, e-mail, Teams, Telegram, webhook).</summary>
public interface INotificationSink
{
    string Name { get; }
    Task SendAsync(Alarm alarm, bool recovered, CancellationToken ct = default);
}
