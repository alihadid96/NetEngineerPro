using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NetEngineerPro.Core.Models;

namespace NetEngineerPro.Database;

public sealed class SettingEntry
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>EF Core model. SQLite by default; PostgreSQL and SQL Server for enterprise installations.</summary>
public sealed class NetEngineerDbContext : DbContext
{
    public NetEngineerDbContext(DbContextOptions<NetEngineerDbContext> options) : base(options) { }

    public DbSet<NetworkProject> Projects => Set<NetworkProject>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<CredentialProfile> CredentialProfiles => Set<CredentialProfile>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Port> Ports => Set<Port>();
    public DbSet<MacEntry> MacEntries => Set<MacEntry>();
    public DbSet<ArpEntry> ArpEntries => Set<ArpEntry>();
    public DbSet<NeighborLink> Neighbors => Set<NeighborLink>();
    public DbSet<Vlan> Vlans => Set<Vlan>();
    public DbSet<CableTestResult> CableTests => Set<CableTestResult>();
    public DbSet<Alarm> Alarms => Set<Alarm>();
    public DbSet<PortSample> PortSamples => Set<PortSample>();
    public DbSet<DeviceSample> DeviceSamples => Set<DeviceSample>();
    public DbSet<PortEvent> PortEvents => Set<PortEvent>();
    public DbSet<ConfigBackup> ConfigBackups => Set<ConfigBackup>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<FaultRecord> Faults => Set<FaultRecord>();
    public DbSet<SettingEntry> Settings => Set<SettingEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // SQLite returns DateTime with Kind=Unspecified; everything is stored in UTC.
        b.Properties<DateTime>().HaveConversion<UtcConverter>();
        b.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
        b.Properties<ulong>().HaveConversion<long>();
        b.Properties<ulong?>().HaveConversion<long?>();
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<NetworkProject>().HasKey(x => x.Id);
        m.Entity<Site>().HasIndex(x => x.ProjectId);
        m.Entity<CredentialProfile>().HasIndex(x => x.ProjectId);
        m.Entity<Device>(e =>
        {
            e.HasIndex(x => x.ProjectId);
            e.HasIndex(x => new { x.ProjectId, x.ManagementIp }).IsUnique();
            e.HasIndex(x => x.SerialNumber);
        });
        m.Entity<Port>(e =>
        {
            e.HasIndex(x => new { x.DeviceId, x.IfIndex }).IsUnique();
            e.HasIndex(x => x.Name);
        });
        m.Entity<MacEntry>(e =>
        {
            e.HasIndex(x => new { x.ProjectId, x.Mac });
            e.HasIndex(x => new { x.DeviceId, x.Current });
            e.HasIndex(x => x.IpAddress);
        });
        m.Entity<ArpEntry>(e => { e.HasIndex(x => new { x.ProjectId, x.IpAddress }); e.HasIndex(x => x.Mac); });
        m.Entity<NeighborLink>().HasIndex(x => new { x.ProjectId, x.DeviceId });
        m.Entity<Vlan>().HasIndex(x => x.DeviceId);
        m.Entity<CableTestResult>(e =>
        {
            e.HasIndex(x => new { x.DeviceId, x.IfIndex, x.TimestampUtc });
            e.Property(x => x.Pairs).HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<CablePair>>(v, (JsonSerializerOptions?)null) ?? new List<CablePair>(),
                new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<List<CablePair>>((a, b) => JsonSerializer.Serialize(a, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(b, (JsonSerializerOptions?)null), v => v.Count, v => v.ToList()));
        });
        m.Entity<Alarm>(e => { e.Ignore(x => x.Key); e.HasIndex(x => new { x.ProjectId, x.Cleared }); e.HasIndex(x => x.LastSeenUtc); });
        m.Entity<PortSample>().HasIndex(x => new { x.DeviceId, x.IfIndex, x.TimestampUtc });
        m.Entity<PortSample>().HasIndex(x => x.TimestampUtc);
        m.Entity<DeviceSample>().HasIndex(x => new { x.DeviceId, x.TimestampUtc });
        m.Entity<PortEvent>().HasIndex(x => new { x.DeviceId, x.TimestampUtc });
        m.Entity<ConfigBackup>().HasIndex(x => new { x.DeviceId, x.TimestampUtc });
        m.Entity<AuditEntry>().HasIndex(x => x.TimestampUtc);
        m.Entity<AppUser>().HasIndex(x => x.WindowsAccount).IsUnique();
        m.Entity<FaultRecord>().HasIndex(x => x.ProjectId);
        m.Entity<SettingEntry>().HasKey(x => x.Key);
    }

    sealed class UtcConverter : ValueConverter<DateTime, DateTime>
    {
        public UtcConverter() : base(v => v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc)) { }
    }

    sealed class NullableUtcConverter : ValueConverter<DateTime?, DateTime?>
    {
        public NullableUtcConverter() : base(v => v.HasValue && v.Value.Kind == DateTimeKind.Local ? v.Value.ToUniversalTime() : v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v) { }
    }
}

/// <summary>Creates contexts for the configured provider. Every store operation uses a short-lived context (safe across UI and service).</summary>
public sealed class DbContextFactory
{
    readonly DbContextOptions<NetEngineerDbContext> _options;
    public string Provider { get; }

    public DbContextFactory(string provider, string connectionString)
    {
        Provider = provider.ToLowerInvariant();
        var b = new DbContextOptionsBuilder<NetEngineerDbContext>();
        switch (Provider)
        {
            case "postgresql": b.UseNpgsql(connectionString); break;
            case "sqlserver": b.UseSqlServer(connectionString); break;
            default: b.UseSqlite(connectionString); break;
        }
        _options = b.Options;
    }

    public NetEngineerDbContext Create() => new(_options);
}
