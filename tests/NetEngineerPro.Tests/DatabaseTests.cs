#if !LOCAL_RUNNER
using Microsoft.EntityFrameworkCore;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Services;
using NetEngineerPro.Database;
using NetEngineerPro.Infrastructure;
using NetEngineerPro.Security;
using Xunit;

namespace NetEngineerPro.Tests;

/// <summary>EF Core/SQLite store, audit immutability, application backup/restore and DPAPI (CI on Windows).</summary>
public class DatabaseTests
{
    static async Task<(EfNetworkStore Store, DbContextFactory F, string Path)> NewDbAsync()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nep-test-{Guid.NewGuid():N}.db");
        var f = new DbContextFactory("sqlite", $"Data Source={path}");
        await DatabaseInitializer.InitializeAsync(f);
        return (new EfNetworkStore(f), f, path);
    }

    [Fact]
    public async Task Ef_store_round_trips_entities_and_utc_times()
    {
        var (s, _, _) = await NewDbAsync();
        var p = new NetworkProject { Name = "P" };
        await s.SaveProjectAsync(p);
        var d = new Device { ProjectId = p.Id, ManagementIp = "10.0.0.1", Hostname = "SW1", Vendor = Vendor.Cisco, LastSuccessUtc = DateTime.UtcNow };
        await s.SaveDeviceAsync(d);
        await s.SavePortsAsync(d.Id, new[] { new Port { IfIndex = 1, Name = "Gi1/0/1", InOctets = ulong.MaxValue / 4, OperStatus = OperStatus.Up }, new Port { IfIndex = 2, Name = "Gi1/0/2" } });
        await s.SavePortsAsync(d.Id, new[] { new Port { IfIndex = 1, Name = "Gi1/0/1", Alias = "x" } });
        var ports = await s.GetPortsAsync(d.Id);
        Assert.Single(ports);
        Assert.Equal("x", ports[0].Alias);
        var back = await s.GetDeviceAsync(d.Id);
        Assert.Equal(DateTimeKind.Utc, back!.LastSuccessUtc!.Value.Kind);
        await s.AddCableTestAsync(new CableTestResult { DeviceId = d.Id, IfIndex = 1, Pairs = { new CablePair { Pair = "A", Status = CablePairStatus.Open, FaultDistanceMeters = 12 } } });
        var ct = await s.GetCableTestsAsync(d.Id, 1);
        Assert.Equal(12, ct[0].Pairs[0].FaultDistanceMeters);
        await s.SaveDiscoveryTablesAsync(p.Id, d.Id, new[] { new MacEntry { Mac = "00:11:22:33:44:55", IfIndex = 1 } }, null, null, null, DateTime.UtcNow);
        await s.SaveDiscoveryTablesAsync(p.Id, d.Id, Array.Empty<MacEntry>(), null, null, null, DateTime.UtcNow);
        Assert.Empty(await s.GetMacEntriesAsync(p.Id));
        Assert.Single(await s.GetMacEntriesAsync(p.Id, includeHistory: true));
        await s.SetSettingAsync("k", "v"); await s.SetSettingAsync("k", "w");
        Assert.Equal("w", await s.GetSettingAsync("k"));
    }

    [Fact]
    public async Task Audit_records_are_append_only_and_chained()
    {
        var (s, f, _) = await NewDbAsync();
        await s.AppendAuditAsync(new AuditEntry { User = "u", Operation = "Disable port", Result = "Success" });
        await s.AppendAuditAsync(new AuditEntry { User = "u", Operation = "Enable port", Result = "Success" });
        Assert.Null(AuditChain.Verify(await s.GetAuditAsync()));
        await using var db = f.Create();
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE Audit SET Result='x'"));
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM Audit"));
    }

    [Fact]
    public async Task Full_scenarios_run_on_the_sqlite_store()
    {
        var (s, _, _) = await NewDbAsync();
        var env = new TestEnv(s);
        await env.DiscoverAndPollAsync(2);
        var (d, p) = await env.PortAsync("ACC-HW-01", "GigabitEthernet0/0/17");
        var r = await env.Workflow.RunAsync(d, p, new NetEngineerPro.Diagnostics.DiagnoseOptions(), (x, y) => Task.FromResult(true), null, "t");
        Assert.Equal(ProblemType.OpenCablePair, r.Assessment.Primary.Problem);
        var faults = await new NetEngineerPro.Diagnostics.HealthScanner(s, env.Engine).ScanAsync(env.Project.Id);
        Assert.Contains(faults, x => x.Problem == ProblemType.UplinkFailure);
    }

    [Fact]
    public async Task Application_backup_restore_and_integrity()
    {
        var dir = Directory.CreateTempSubdirectory("nep-home").FullName;
        AppPaths.Override(dir);
        var cfg = new AppConfiguration();
        var f = new DbContextFactory("sqlite", cfg.EffectiveConnectionString);
        await DatabaseInitializer.InitializeAsync(f);
        var s = new EfNetworkStore(f);
        await s.SaveProjectAsync(new NetworkProject { Name = "Backed up" });
        var file = await AppBackupService.CreateAsync(cfg, "pass-123");
        await Assert.ThrowsAsync<InvalidDataException>(() => AppBackupService.VerifyAndStageAsync(file, "wrong"));
        var bytes = await File.ReadAllBytesAsync(file); bytes[^5] ^= 0xFF; var bad = file + ".bad"; await File.WriteAllBytesAsync(bad, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => AppBackupService.VerifyAndStageAsync(bad, "pass-123"));
        await s.DeleteProjectAsync((await s.GetProjectsAsync())[0].Id);
        Assert.Empty(await s.GetProjectsAsync());
        await AppBackupService.VerifyAndStageAsync(file, "pass-123");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.True(AppBackupService.ApplyPendingRestore());
        Assert.Single(await new EfNetworkStore(new DbContextFactory("sqlite", cfg.EffectiveConnectionString)).GetProjectsAsync());
    }

    [Fact]
    public void Dpapi_protects_secrets_on_windows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var p = new DpapiProtector();
        var c = p.Protect("community-string");
        Assert.DoesNotContain("community", System.Text.Encoding.UTF8.GetString(c));
        Assert.Equal("community-string", p.Unprotect(c));
    }
}
#endif
