using System.Security.Cryptography;
using System.Text;
using NetEngineerPro.Core.Models;

namespace NetEngineerPro.Core.Services;

/// <summary>Thread-safe in-memory store used by automated tests. Mirrors the semantics of the EF Core store.</summary>
public sealed class InMemoryNetworkStore : INetworkStore
{
    readonly object _l = new();
    readonly List<NetworkProject> _projects = new();
    readonly List<Site> _sites = new();
    readonly List<CredentialProfile> _creds = new();
    readonly List<Device> _devices = new();
    readonly List<Port> _ports = new();
    readonly List<MacEntry> _macs = new();
    readonly List<ArpEntry> _arp = new();
    readonly List<NeighborLink> _nb = new();
    readonly List<Vlan> _vlans = new();
    readonly List<PortSample> _ps = new();
    readonly List<DeviceSample> _ds = new();
    readonly List<PortEvent> _ev = new();
    readonly List<CableTestResult> _ct = new();
    readonly List<Alarm> _alarms = new();
    readonly List<FaultRecord> _faults = new();
    readonly List<ConfigBackup> _backups = new();
    readonly List<AuditEntry> _audit = new();
    readonly List<AppUser> _users = new();
    readonly Dictionary<string, string> _settings = new();
    long _seq;

    T L<T>(Func<T> f) { lock (_l) return f(); }
    Task Do(Action a) { lock (_l) a(); return Task.CompletedTask; }
    static void Upsert<T>(List<T> list, T item, Func<T, bool> same) { var i = list.FindIndex(x => same(x)); if (i >= 0) list[i] = item; else list.Add(item); }

    public Task<List<NetworkProject>> GetProjectsAsync() => Task.FromResult(L(() => _projects.ToList()));
    public Task SaveProjectAsync(NetworkProject p) => Do(() => Upsert(_projects, p, x => x.Id == p.Id));
    public Task DeleteProjectAsync(Guid id) => Do(() =>
    {
        _projects.RemoveAll(x => x.Id == id);
        var devs = _devices.Where(d => d.ProjectId == id).Select(d => d.Id).ToHashSet();
        _devices.RemoveAll(d => d.ProjectId == id); _ports.RemoveAll(p => devs.Contains(p.DeviceId));
        _creds.RemoveAll(c => c.ProjectId == id); _alarms.RemoveAll(a => a.ProjectId == id); _macs.RemoveAll(m => m.ProjectId == id);
    });
    public Task<List<Site>> GetSitesAsync(Guid projectId) => Task.FromResult(L(() => _sites.Where(s => s.ProjectId == projectId).ToList()));
    public Task SaveSiteAsync(Site s) => Do(() => Upsert(_sites, s, x => x.Id == s.Id));

    public Task<List<CredentialProfile>> GetCredentialProfilesAsync(Guid projectId) => Task.FromResult(L(() => _creds.Where(c => c.ProjectId == projectId).ToList()));
    public Task<CredentialProfile?> GetCredentialProfileAsync(Guid id) => Task.FromResult(L(() => _creds.FirstOrDefault(c => c.Id == id)));
    public Task SaveCredentialProfileAsync(CredentialProfile c) => Do(() => Upsert(_creds, c, x => x.Id == c.Id));
    public Task DeleteCredentialProfileAsync(Guid id) => Do(() => _creds.RemoveAll(c => c.Id == id));

    public Task<List<Device>> GetDevicesAsync(Guid projectId) => Task.FromResult(L(() => _devices.Where(d => d.ProjectId == projectId).ToList()));
    public Task<Device?> GetDeviceAsync(Guid id) => Task.FromResult(L(() => _devices.FirstOrDefault(d => d.Id == id)));
    public Task SaveDeviceAsync(Device d) => Do(() => Upsert(_devices, d, x => x.Id == d.Id));
    public Task DeleteDeviceAsync(Guid id) => Do(() => { _devices.RemoveAll(d => d.Id == id); _ports.RemoveAll(p => p.DeviceId == id); });

    public Task<List<Port>> GetPortsAsync(Guid deviceId) => Task.FromResult(L(() => _ports.Where(p => p.DeviceId == deviceId).OrderBy(p => p.IfIndex).ToList()));
    public Task<List<Port>> GetProjectPortsAsync(Guid projectId) => Task.FromResult(L(() =>
    {
        var ids = _devices.Where(d => d.ProjectId == projectId).Select(d => d.Id).ToHashSet();
        return _ports.Where(p => ids.Contains(p.DeviceId)).ToList();
    }));
    public Task SavePortsAsync(Guid deviceId, IReadOnlyList<Port> ports) => Do(() =>
    {
        var keep = ports.Select(p => p.IfIndex).ToHashSet();
        _ports.RemoveAll(p => p.DeviceId == deviceId && !keep.Contains(p.IfIndex));
        foreach (var p in ports) { p.DeviceId = deviceId; Upsert(_ports, p, x => x.DeviceId == deviceId && x.IfIndex == p.IfIndex); }
    });
    public Task UpdatePortAsync(Port port) => Do(() => Upsert(_ports, port, x => x.DeviceId == port.DeviceId && x.IfIndex == port.IfIndex));

    public Task SaveDiscoveryTablesAsync(Guid projectId, Guid deviceId, IReadOnlyList<MacEntry>? macs, IReadOnlyList<ArpEntry>? arp, IReadOnlyList<NeighborLink>? neighbors, IReadOnlyList<Vlan>? vlans, DateTime nowUtc) => Do(() =>
    {
        if (macs != null)
        {
            var current = _macs.Where(m => m.DeviceId == deviceId && m.Current).ToList();
            foreach (var m in macs)
            {
                var ex = current.FirstOrDefault(c => c.Mac == m.Mac && c.IfIndex == m.IfIndex && c.Vlan == m.Vlan);
                if (ex != null) { ex.LastSeenUtc = nowUtc; ex.OnUplink = m.OnUplink; ex.PortName = m.PortName; current.Remove(ex); }
                else { m.Id = ++_seq; m.ProjectId = projectId; m.DeviceId = deviceId; m.FirstSeenUtc = nowUtc; m.LastSeenUtc = nowUtc; m.Current = true; _macs.Add(m); }
            }
            foreach (var gone in current) gone.Current = false; // kept as history (endpoint movement)
        }
        if (arp != null) { _arp.RemoveAll(a => a.DeviceId == deviceId); foreach (var a in arp) { a.Id = ++_seq; a.ProjectId = projectId; a.DeviceId = deviceId; _arp.Add(a); } }
        if (neighbors != null) { _nb.RemoveAll(n => n.DeviceId == deviceId); foreach (var n in neighbors) { n.Id = ++_seq; n.ProjectId = projectId; n.DeviceId = deviceId; _nb.Add(n); } }
        if (vlans != null) { _vlans.RemoveAll(v => v.DeviceId == deviceId); foreach (var v in vlans) { v.Id = ++_seq; v.DeviceId = deviceId; _vlans.Add(v); } }
    });
    public Task<List<MacEntry>> GetMacEntriesAsync(Guid projectId, bool includeHistory = false) => Task.FromResult(L(() => _macs.Where(m => m.ProjectId == projectId && (includeHistory || m.Current)).ToList()));
    public Task AddMacEntriesAsync(IReadOnlyList<MacEntry> entries) => Do(() => { foreach (var m in entries) { m.Id = ++_seq; _macs.Add(m); } });
    public Task<List<ArpEntry>> GetArpEntriesAsync(Guid projectId) => Task.FromResult(L(() => _arp.Where(a => a.ProjectId == projectId).ToList()));
    public Task<List<NeighborLink>> GetNeighborsAsync(Guid projectId) => Task.FromResult(L(() => _nb.Where(n => n.ProjectId == projectId).ToList()));
    public Task<List<Vlan>> GetVlansAsync(Guid deviceId) => Task.FromResult(L(() => _vlans.Where(v => v.DeviceId == deviceId).ToList()));

    public Task AddSamplesAsync(DeviceSample? device, IReadOnlyList<PortSample> ports) => Do(() => { if (device != null) _ds.Add(device); _ps.AddRange(ports); });
    public Task<List<PortSample>> GetPortSamplesAsync(Guid deviceId, int ifIndex, DateTime fromUtc, DateTime toUtc) =>
        Task.FromResult(L(() => _ps.Where(s => s.DeviceId == deviceId && s.IfIndex == ifIndex && s.TimestampUtc >= fromUtc && s.TimestampUtc <= toUtc).OrderBy(s => s.TimestampUtc).ToList()));
    public Task<List<DeviceSample>> GetDeviceSamplesAsync(Guid deviceId, DateTime fromUtc, DateTime toUtc) =>
        Task.FromResult(L(() => _ds.Where(s => s.DeviceId == deviceId && s.TimestampUtc >= fromUtc && s.TimestampUtc <= toUtc).OrderBy(s => s.TimestampUtc).ToList()));
    public Task AddPortEventsAsync(IReadOnlyList<PortEvent> events) => Do(() => _ev.AddRange(events));
    public Task<List<PortEvent>> GetPortEventsAsync(Guid deviceId, int? ifIndex, DateTime sinceUtc) =>
        Task.FromResult(L(() => _ev.Where(e => e.DeviceId == deviceId && (ifIndex == null || e.IfIndex == ifIndex) && e.TimestampUtc >= sinceUtc).OrderBy(e => e.TimestampUtc).ToList()));

    public Task AddCableTestAsync(CableTestResult r) => Do(() => _ct.Add(r));
    public Task<List<CableTestResult>> GetCableTestsAsync(Guid deviceId, int? ifIndex = null, int max = 50) =>
        Task.FromResult(L(() => _ct.Where(c => c.DeviceId == deviceId && (ifIndex == null || c.IfIndex == ifIndex)).OrderByDescending(c => c.TimestampUtc).Take(max).ToList()));

    public Task<List<Alarm>> GetAlarmsAsync(Guid projectId, bool activeOnly, DateTime? sinceUtc = null) =>
        Task.FromResult(L(() => _alarms.Where(a => a.ProjectId == projectId && (!activeOnly || !a.Cleared) && (sinceUtc == null || a.LastSeenUtc >= sinceUtc)).ToList()));
    public Task SaveAlarmAsync(Alarm a) => Do(() => Upsert(_alarms, a, x => x.Id == a.Id));

    public Task SaveFaultsAsync(Guid projectId, IReadOnlyList<FaultRecord> faults) => Do(() => { _faults.RemoveAll(f => f.ProjectId == projectId); _faults.AddRange(faults); });
    public Task<List<FaultRecord>> GetFaultsAsync(Guid projectId) => Task.FromResult(L(() => _faults.Where(f => f.ProjectId == projectId).ToList()));

    public Task AddConfigBackupAsync(ConfigBackup b) => Do(() => _backups.Add(b));
    public Task<List<ConfigBackup>> GetConfigBackupsAsync(Guid deviceId) => Task.FromResult(L(() => _backups.Where(b => b.DeviceId == deviceId).OrderByDescending(b => b.TimestampUtc).ToList()));

    public Task AppendAuditAsync(AuditEntry e) => Do(() =>
    {
        e.Id = ++_seq;
        e.ChainHash = AuditChain.Hash(_audit.LastOrDefault()?.ChainHash ?? "", e);
        _audit.Add(e);
    });
    public Task<List<AuditEntry>> GetAuditAsync(DateTime? fromUtc = null, DateTime? toUtc = null, string? search = null) =>
        Task.FromResult(L(() => _audit.Where(a => (fromUtc == null || a.TimestampUtc >= fromUtc) && (toUtc == null || a.TimestampUtc <= toUtc)
            && (string.IsNullOrEmpty(search) || (a.Operation + a.DeviceName + a.User + a.Interface + a.Result).Contains(search, StringComparison.OrdinalIgnoreCase))).ToList()));

    public Task<List<AppUser>> GetUsersAsync() => Task.FromResult(L(() => _users.ToList()));
    public Task SaveUserAsync(AppUser u) => Do(() => Upsert(_users, u, x => x.Id == u.Id));
    public Task<string?> GetSettingAsync(string key) => Task.FromResult(L(() => _settings.TryGetValue(key, out var v) ? v : null));
    public Task SetSettingAsync(string key, string value) => Do(() => _settings[key] = value);
    public Task<int> PurgeHistoryAsync(DateTime olderThanUtc) => Task.FromResult(L(() => _ps.RemoveAll(s => s.TimestampUtc < olderThanUtc) + _ds.RemoveAll(s => s.TimestampUtc < olderThanUtc)));
}

/// <summary>Tamper-evident audit trail: each record hashes the previous record's hash with its own content.</summary>
public static class AuditChain
{
    public static string Hash(string previous, AuditEntry e)
    {
        var text = string.Join("|", previous, e.TimestampUtc.ToString("O"), e.User, e.DeviceId, e.Interface, e.Operation, e.PreviousConfiguration, e.ProposedConfiguration, e.Result, e.Approval, e.RollbackResult);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Returns the id of the first record whose hash does not match, or null when the chain is intact.</summary>
    public static long? Verify(IEnumerable<AuditEntry> ordered)
    {
        var prev = "";
        foreach (var e in ordered)
        {
            if (Hash(prev, e) != e.ChainHash) return e.Id;
            prev = e.ChainHash;
        }
        return null;
    }
}
