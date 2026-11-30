using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;

namespace NetEngineerPro.Database;

/// <summary>EF Core implementation of the persistence boundary.</summary>
public sealed class EfNetworkStore : INetworkStore
{
    readonly DbContextFactory _f;
    static readonly SemaphoreSlim AuditLock = new(1, 1);
    public EfNetworkStore(DbContextFactory factory) { _f = factory; }

    NetEngineerDbContext Db() => _f.Create();

    async Task Upsert<T>(T entity, Func<NetEngineerDbContext, Task<T?>> find) where T : class
    {
        await using var db = Db();
        var existing = await find(db).ConfigureAwait(false);
        if (existing == null) db.Add(entity);
        else db.Entry(existing).CurrentValues.SetValues(entity);
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    // ---- projects / sites / credentials
    public async Task<List<NetworkProject>> GetProjectsAsync() { await using var db = Db(); return await db.Projects.AsNoTracking().OrderBy(p => p.Name).ToListAsync().ConfigureAwait(false); }
    public Task SaveProjectAsync(NetworkProject p) => Upsert(p, db => db.Projects.FindAsync(p.Id).AsTask());
    public async Task DeleteProjectAsync(Guid id)
    {
        await using var db = Db();
        var devs = await db.Devices.Where(d => d.ProjectId == id).Select(d => d.Id).ToListAsync().ConfigureAwait(false);
        await db.Ports.Where(p => devs.Contains(p.DeviceId)).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.PortSamples.Where(p => devs.Contains(p.DeviceId)).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.DeviceSamples.Where(p => devs.Contains(p.DeviceId)).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.PortEvents.Where(p => devs.Contains(p.DeviceId)).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.CableTests.Where(p => devs.Contains(p.DeviceId)).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.ConfigBackups.Where(p => devs.Contains(p.DeviceId)).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Vlans.Where(p => devs.Contains(p.DeviceId)).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.MacEntries.Where(p => p.ProjectId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.ArpEntries.Where(p => p.ProjectId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Neighbors.Where(p => p.ProjectId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Alarms.Where(p => p.ProjectId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Faults.Where(p => p.ProjectId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Devices.Where(p => p.ProjectId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.CredentialProfiles.Where(p => p.ProjectId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Sites.Where(p => p.ProjectId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Projects.Where(p => p.Id == id).ExecuteDeleteAsync().ConfigureAwait(false);
    }
    public async Task<List<Site>> GetSitesAsync(Guid projectId) { await using var db = Db(); return await db.Sites.AsNoTracking().Where(s => s.ProjectId == projectId).ToListAsync().ConfigureAwait(false); }
    public Task SaveSiteAsync(Site s) => Upsert(s, db => db.Sites.FindAsync(s.Id).AsTask());
    public async Task<List<CredentialProfile>> GetCredentialProfilesAsync(Guid projectId) { await using var db = Db(); return await db.CredentialProfiles.AsNoTracking().Where(c => c.ProjectId == projectId).OrderBy(c => c.Name).ToListAsync().ConfigureAwait(false); }
    public async Task<CredentialProfile?> GetCredentialProfileAsync(Guid id) { await using var db = Db(); return await db.CredentialProfiles.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id).ConfigureAwait(false); }
    public Task SaveCredentialProfileAsync(CredentialProfile c) => Upsert(c, db => db.CredentialProfiles.FindAsync(c.Id).AsTask());
    public async Task DeleteCredentialProfileAsync(Guid id) { await using var db = Db(); await db.CredentialProfiles.Where(c => c.Id == id).ExecuteDeleteAsync().ConfigureAwait(false); }

    // ---- devices / ports
    public async Task<List<Device>> GetDevicesAsync(Guid projectId) { await using var db = Db(); return await db.Devices.AsNoTracking().Where(d => d.ProjectId == projectId).OrderBy(d => d.Hostname).ToListAsync().ConfigureAwait(false); }
    public async Task<Device?> GetDeviceAsync(Guid id) { await using var db = Db(); return await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id).ConfigureAwait(false); }
    public Task SaveDeviceAsync(Device d) => Upsert(d, db => db.Devices.FindAsync(d.Id).AsTask());
    public async Task DeleteDeviceAsync(Guid id)
    {
        await using var db = Db();
        await db.Ports.Where(p => p.DeviceId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.MacEntries.Where(p => p.DeviceId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Neighbors.Where(p => p.DeviceId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Vlans.Where(p => p.DeviceId == id).ExecuteDeleteAsync().ConfigureAwait(false);
        await db.Devices.Where(d => d.Id == id).ExecuteDeleteAsync().ConfigureAwait(false);
    }
    public async Task<List<Port>> GetPortsAsync(Guid deviceId) { await using var db = Db(); return await db.Ports.AsNoTracking().Where(p => p.DeviceId == deviceId).OrderBy(p => p.IfIndex).ToListAsync().ConfigureAwait(false); }
    public async Task<List<Port>> GetProjectPortsAsync(Guid projectId)
    {
        await using var db = Db();
        return await db.Ports.AsNoTracking().Where(p => db.Devices.Any(d => d.Id == p.DeviceId && d.ProjectId == projectId)).ToListAsync().ConfigureAwait(false);
    }
    public async Task SavePortsAsync(Guid deviceId, IReadOnlyList<Port> ports)
    {
        await using var db = Db();
        var existing = await db.Ports.Where(p => p.DeviceId == deviceId).ToDictionaryAsync(p => p.IfIndex).ConfigureAwait(false);
        foreach (var p in ports)
        {
            p.DeviceId = deviceId;
            if (existing.Remove(p.IfIndex, out var cur)) { p.Id = cur.Id; db.Entry(cur).CurrentValues.SetValues(p); }
            else db.Ports.Add(p);
        }
        db.Ports.RemoveRange(existing.Values);
        await db.SaveChangesAsync().ConfigureAwait(false);
    }
    public async Task UpdatePortAsync(Port port)
    {
        await using var db = Db();
        var cur = await db.Ports.FirstOrDefaultAsync(p => p.DeviceId == port.DeviceId && p.IfIndex == port.IfIndex).ConfigureAwait(false);
        if (cur == null) db.Ports.Add(port); else { port.Id = cur.Id; db.Entry(cur).CurrentValues.SetValues(port); }
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    // ---- discovery tables
    public async Task SaveDiscoveryTablesAsync(Guid projectId, Guid deviceId, IReadOnlyList<MacEntry>? macs, IReadOnlyList<ArpEntry>? arp, IReadOnlyList<NeighborLink>? neighbors, IReadOnlyList<Vlan>? vlans, DateTime nowUtc)
    {
        await using var db = Db();
        if (macs != null)
        {
            var current = await db.MacEntries.Where(m => m.DeviceId == deviceId && m.Current).ToListAsync().ConfigureAwait(false);
            var index = current.GroupBy(c => (c.Mac, c.IfIndex, c.Vlan)).ToDictionary(g => g.Key, g => g.First());
            foreach (var m in macs)
            {
                if (index.Remove((m.Mac, m.IfIndex, m.Vlan), out var ex))
                {
                    ex.LastSeenUtc = nowUtc; ex.OnUplink = m.OnUplink; ex.PortName = m.PortName;
                    if (m.IpAddress.Length > 0) ex.IpAddress = m.IpAddress;
                    if (m.Manufacturer.Length > 0) ex.Manufacturer = m.Manufacturer;
                }
                else
                {
                    m.Id = 0; m.ProjectId = projectId; m.DeviceId = deviceId; m.FirstSeenUtc = nowUtc; m.LastSeenUtc = nowUtc; m.Current = true;
                    db.MacEntries.Add(m);
                }
            }
            foreach (var gone in index.Values) gone.Current = false; // kept as history (endpoint movement, previous locations)
        }
        if (arp != null)
        {
            await db.ArpEntries.Where(a => a.DeviceId == deviceId).ExecuteDeleteAsync().ConfigureAwait(false);
            foreach (var a in arp) { a.Id = 0; a.ProjectId = projectId; a.DeviceId = deviceId; db.ArpEntries.Add(a); }
        }
        if (neighbors != null)
        {
            await db.Neighbors.Where(n => n.DeviceId == deviceId).ExecuteDeleteAsync().ConfigureAwait(false);
            foreach (var n in neighbors) { n.Id = 0; n.ProjectId = projectId; n.DeviceId = deviceId; db.Neighbors.Add(n); }
        }
        if (vlans != null)
        {
            await db.Vlans.Where(v => v.DeviceId == deviceId).ExecuteDeleteAsync().ConfigureAwait(false);
            foreach (var v in vlans) { v.Id = 0; v.DeviceId = deviceId; db.Vlans.Add(v); }
        }
        await db.SaveChangesAsync().ConfigureAwait(false);
    }
    public async Task<List<MacEntry>> GetMacEntriesAsync(Guid projectId, bool includeHistory = false) { await using var db = Db(); return await db.MacEntries.AsNoTracking().Where(m => m.ProjectId == projectId && (includeHistory || m.Current)).ToListAsync().ConfigureAwait(false); }
    public async Task AddMacEntriesAsync(IReadOnlyList<MacEntry> entries) { await using var db = Db(); foreach (var e in entries) { e.Id = 0; db.MacEntries.Add(e); } await db.SaveChangesAsync().ConfigureAwait(false); }
    public async Task<List<ArpEntry>> GetArpEntriesAsync(Guid projectId) { await using var db = Db(); return await db.ArpEntries.AsNoTracking().Where(a => a.ProjectId == projectId).ToListAsync().ConfigureAwait(false); }
    public async Task<List<NeighborLink>> GetNeighborsAsync(Guid projectId) { await using var db = Db(); return await db.Neighbors.AsNoTracking().Where(n => n.ProjectId == projectId).ToListAsync().ConfigureAwait(false); }
    public async Task<List<Vlan>> GetVlansAsync(Guid deviceId) { await using var db = Db(); return await db.Vlans.AsNoTracking().Where(v => v.DeviceId == deviceId).OrderBy(v => v.VlanId).ToListAsync().ConfigureAwait(false); }

    // ---- history
    public async Task AddSamplesAsync(DeviceSample? device, IReadOnlyList<PortSample> ports)
    {
        await using var db = Db();
        if (device != null) db.DeviceSamples.Add(device);
        foreach (var p in ports) { p.Id = 0; db.PortSamples.Add(p); }
        await db.SaveChangesAsync().ConfigureAwait(false);
    }
    public async Task<List<PortSample>> GetPortSamplesAsync(Guid deviceId, int ifIndex, DateTime fromUtc, DateTime toUtc)
    { await using var db = Db(); return await db.PortSamples.AsNoTracking().Where(s => s.DeviceId == deviceId && s.IfIndex == ifIndex && s.TimestampUtc >= fromUtc && s.TimestampUtc <= toUtc).OrderBy(s => s.TimestampUtc).ToListAsync().ConfigureAwait(false); }
    public async Task<List<DeviceSample>> GetDeviceSamplesAsync(Guid deviceId, DateTime fromUtc, DateTime toUtc)
    { await using var db = Db(); return await db.DeviceSamples.AsNoTracking().Where(s => s.DeviceId == deviceId && s.TimestampUtc >= fromUtc && s.TimestampUtc <= toUtc).OrderBy(s => s.TimestampUtc).ToListAsync().ConfigureAwait(false); }
    public async Task AddPortEventsAsync(IReadOnlyList<PortEvent> events) { await using var db = Db(); foreach (var e in events) { e.Id = 0; db.PortEvents.Add(e); } await db.SaveChangesAsync().ConfigureAwait(false); }
    public async Task<List<PortEvent>> GetPortEventsAsync(Guid deviceId, int? ifIndex, DateTime sinceUtc)
    { await using var db = Db(); return await db.PortEvents.AsNoTracking().Where(e => e.DeviceId == deviceId && (ifIndex == null || e.IfIndex == ifIndex) && e.TimestampUtc >= sinceUtc).OrderBy(e => e.TimestampUtc).ToListAsync().ConfigureAwait(false); }

    public async Task AddCableTestAsync(CableTestResult r) { await using var db = Db(); db.CableTests.Add(r); await db.SaveChangesAsync().ConfigureAwait(false); }
    public async Task<List<CableTestResult>> GetCableTestsAsync(Guid deviceId, int? ifIndex = null, int max = 50)
    { await using var db = Db(); return await db.CableTests.AsNoTracking().Where(c => c.DeviceId == deviceId && (ifIndex == null || c.IfIndex == ifIndex)).OrderByDescending(c => c.TimestampUtc).Take(max).ToListAsync().ConfigureAwait(false); }

    public async Task<List<Alarm>> GetAlarmsAsync(Guid projectId, bool activeOnly, DateTime? sinceUtc = null)
    { await using var db = Db(); return await db.Alarms.AsNoTracking().Where(a => a.ProjectId == projectId && (!activeOnly || !a.Cleared) && (sinceUtc == null || a.LastSeenUtc >= sinceUtc)).OrderByDescending(a => a.LastSeenUtc).ToListAsync().ConfigureAwait(false); }
    public Task SaveAlarmAsync(Alarm a) => Upsert(a, db => db.Alarms.FindAsync(a.Id).AsTask());

    public async Task SaveFaultsAsync(Guid projectId, IReadOnlyList<FaultRecord> faults)
    {
        await using var db = Db();
        await db.Faults.Where(f => f.ProjectId == projectId).ExecuteDeleteAsync().ConfigureAwait(false);
        db.Faults.AddRange(faults);
        await db.SaveChangesAsync().ConfigureAwait(false);
    }
    public async Task<List<FaultRecord>> GetFaultsAsync(Guid projectId) { await using var db = Db(); return await db.Faults.AsNoTracking().Where(f => f.ProjectId == projectId).OrderBy(f => f.Severity).ThenByDescending(f => f.ImpactScore).ToListAsync().ConfigureAwait(false); }

    public async Task AddConfigBackupAsync(ConfigBackup b) { await using var db = Db(); db.ConfigBackups.Add(b); await db.SaveChangesAsync().ConfigureAwait(false); }
    public async Task<List<ConfigBackup>> GetConfigBackupsAsync(Guid deviceId) { await using var db = Db(); return await db.ConfigBackups.AsNoTracking().Where(b => b.DeviceId == deviceId).OrderByDescending(b => b.TimestampUtc).ToListAsync().ConfigureAwait(false); }

    public async Task AppendAuditAsync(AuditEntry e)
    {
        await AuditLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await using var db = Db();
            await using var tx = await db.Database.BeginTransactionAsync().ConfigureAwait(false);
            var prev = await db.Audit.OrderByDescending(a => a.Id).Select(a => a.ChainHash).FirstOrDefaultAsync().ConfigureAwait(false) ?? "";
            e.Id = 0;
            e.ChainHash = AuditChain.Hash(prev, e);
            db.Audit.Add(e);
            await db.SaveChangesAsync().ConfigureAwait(false);
            await tx.CommitAsync().ConfigureAwait(false);
        }
        finally { AuditLock.Release(); }
    }
    public async Task<List<AuditEntry>> GetAuditAsync(DateTime? fromUtc = null, DateTime? toUtc = null, string? search = null)
    {
        await using var db = Db();
        var q = db.Audit.AsNoTracking().AsQueryable();
        if (fromUtc != null) q = q.Where(a => a.TimestampUtc >= fromUtc);
        if (toUtc != null) q = q.Where(a => a.TimestampUtc <= toUtc);
        var list = await q.OrderBy(a => a.Id).ToListAsync().ConfigureAwait(false);
        return string.IsNullOrEmpty(search) ? list : list.Where(a => (a.Operation + a.DeviceName + a.User + a.Interface + a.Result).Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public async Task<List<AppUser>> GetUsersAsync() { await using var db = Db(); return await db.Users.AsNoTracking().ToListAsync().ConfigureAwait(false); }
    public Task SaveUserAsync(AppUser u) => Upsert(u, db => db.Users.FindAsync(u.Id).AsTask());

    public async Task<string?> GetSettingAsync(string key) { await using var db = Db(); return (await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key).ConfigureAwait(false))?.Value; }
    public async Task SetSettingAsync(string key, string value)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var db = Db();
                var s = await db.Settings.FindAsync(key).ConfigureAwait(false);
                if (s == null) db.Settings.Add(new SettingEntry { Key = key, Value = value });
                else { s.Value = value; s.UpdatedUtc = DateTime.UtcNow; }
                await db.SaveChangesAsync().ConfigureAwait(false);
                return;
            }
            catch (DbUpdateException) when (attempt < 2) { await Task.Delay(50).ConfigureAwait(false); }
        }
    }

    public async Task<int> PurgeHistoryAsync(DateTime olderThanUtc)
    {
        await using var db = Db();
        var n = await db.PortSamples.Where(s => s.TimestampUtc < olderThanUtc).ExecuteDeleteAsync().ConfigureAwait(false);
        n += await db.DeviceSamples.Where(s => s.TimestampUtc < olderThanUtc).ExecuteDeleteAsync().ConfigureAwait(false);
        n += await db.PortEvents.Where(s => s.TimestampUtc < olderThanUtc).ExecuteDeleteAsync().ConfigureAwait(false);
        n += await db.MacEntries.Where(s => !s.Current && s.LastSeenUtc < olderThanUtc).ExecuteDeleteAsync().ConfigureAwait(false);
        n += await db.Alarms.Where(s => s.Cleared && s.LastSeenUtc < olderThanUtc).ExecuteDeleteAsync().ConfigureAwait(false);
        return n;
    }
}

/// <summary>Creates/migrates the schema, enables WAL for concurrent service + desktop access, and makes the audit table append-only.</summary>
public static class DatabaseInitializer
{
    public static async Task InitializeAsync(DbContextFactory f)
    {
        await using var db = f.Create();
        if (db.Database.GetMigrations().Any()) await db.Database.MigrateAsync().ConfigureAwait(false);
        else await db.Database.EnsureCreatedAsync().ConfigureAwait(false);
        if (f.Provider == "sqlite")
        {
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;").ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER IF NOT EXISTS audit_no_update BEFORE UPDATE ON Audit BEGIN SELECT RAISE(ABORT, 'audit records are append-only'); END;").ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER IF NOT EXISTS audit_no_delete BEFORE DELETE ON Audit BEGIN SELECT RAISE(ABORT, 'audit records are append-only'); END;").ConfigureAwait(false);
        }
    }

    /// <summary>Consistent online copy of the SQLite database (safe while the service is writing).</summary>
    public static void BackupSqlite(string connectionString, string destinationPath)
    {
        using var src = new SqliteConnection(connectionString);
        src.Open();
        using var dst = new SqliteConnection($"Data Source={destinationPath};Pooling=False");
        dst.Open();
        src.BackupDatabase(dst);
    }

    public static bool CheckIntegrity(string sqlitePath, out string result)
    {
        using var c = new SqliteConnection($"Data Source={sqlitePath};Mode=ReadOnly;Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        result = cmd.ExecuteScalar()?.ToString() ?? "";
        return result == "ok";
    }
}
