using System.Security.Cryptography;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Util;
using NetEngineerPro.Security;
using Xunit;

namespace NetEngineerPro.Tests;

public class UtilTests
{
    static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Counter_rates_handle_wrap_reset_and_restart()
    {
        var ok = CounterMath.Rate(1000, T0, 61_000, T0.AddSeconds(60), true);
        Assert.Equal(1000, ok.PerSecond);
        // 32-bit wrap on a 1 Gb/s link (max 125 MB/s)
        var wrap = CounterMath.Rate(uint.MaxValue - 999, T0, 1000, T0.AddSeconds(60), false, maxPlausiblePerSecond: 125_000_000);
        Assert.Equal(CounterOutcome.Ok, wrap.Outcome);
        Assert.Equal(2000.0 / 60, wrap.PerSecond!.Value, 6);
        // Counter cleared ("clear counters"): implausible wrap → discarded
        var reset = CounterMath.Rate(3_000_000_000, T0, 10, T0.AddSeconds(60), false, maxPlausiblePerSecond: 1_250_000);
        Assert.Equal(CounterOutcome.CounterReset, reset.Outcome);
        Assert.Equal(CounterOutcome.CounterReset, CounterMath.Rate(5000, T0, 10, T0.AddSeconds(60), true).Outcome);
        // Device restart (sysUpTime went backwards)
        Assert.Equal(CounterOutcome.DeviceRestarted, CounterMath.Rate(5000, T0, 9000, T0.AddSeconds(60), true, 100_000, 30).Outcome);
        Assert.Equal(CounterOutcome.FirstSample, CounterMath.Rate(null, null, 5, T0, true).Outcome);
        Assert.Equal(50, CounterMath.Utilization(500_000_000, 1000));
    }

    [Fact]
    public void Port_merge_records_transitions_and_keeps_history()
    {
        var stored = new Port { IfIndex = 3, OperStatus = OperStatus.Up, InOctets = 0, OutOctets = 0, CrcErrors = 0, LastPolledUtc = T0, EverConnected = true, Reserved = true, ReservedFor = "x", SpeedMbps = 1000, AdminStatus = AdminStatus.Up };
        var fresh = new Port { IfIndex = 3, OperStatus = OperStatus.Down, InOctets = 7_500_000, OutOctets = 0, CrcErrors = 60, SpeedMbps = null, AdminStatus = AdminStatus.Up };
        var r = PortStateMerger.Merge(stored, fresh, Guid.NewGuid(), T0.AddSeconds(60), 1000, 1060, false);
        Assert.Single(r.Events);
        Assert.Equal("LinkDown", r.Events[0].Event);
        Assert.Equal(T0.AddSeconds(60), r.Port.LastLinkDownUtc);
        Assert.True(r.Port.Reserved);
        Assert.Equal(60, r.Port.CrcPerMinute);
        Assert.Equal(1_000_000, r.Port.InBps);
    }

    [Fact]
    public void Ip_targets_ranges_and_subnets()
    {
        var t = IpTools.ParseTargets("10.0.0.1, 10.0.0.10-12\n192.168.1.0/30; core-sw.example.local, 10.0.0.1", out var err);
        Assert.Empty(err);
        Assert.Equal(new[] { "10.0.0.1", "10.0.0.10", "10.0.0.11", "10.0.0.12", "192.168.1.1", "192.168.1.2", "core-sw.example.local" }, t.Select(x => x.Text).ToArray());
        IpTools.ParseTargets("10.0.0.0/8", out var big);
        Assert.Single(big);
        var s = IpTools.Subnet("192.168.10.77/26");
        Assert.Equal("192.168.10.64", s.Network); Assert.Equal("192.168.10.127", s.Broadcast); Assert.Equal("62", s.UsableHosts); Assert.Equal("255.255.255.192", s.Mask);
        Assert.Equal("10.1.2.0", IpTools.Subnet("10.1.2.3 255.255.255.0").Network);
        var v6 = IpTools.Subnet("2001:db8:abcd:12::1/64");
        Assert.Equal("2001:db8:abcd:12::", v6.Network);
        Assert.Equal(4, IpTools.Split("10.0.0.0/24", 26).Count);
        Assert.True(IpTools.IsAuthorized("10.0.0.0/24, 172.16.5.1-172.16.5.20", System.Net.IPAddress.Parse("172.16.5.9")));
        Assert.False(IpTools.IsAuthorized("10.0.0.0/24", System.Net.IPAddress.Parse("10.0.1.1")));
    }

    [Fact]
    public void Mac_formats_normalize()
    {
        Assert.Equal("00:11:22:33:44:55", MacAddress.Normalize("0011.2233.4455"));
        Assert.Equal("00:11:22:33:44:55", MacAddress.Normalize("0011-2233-4455"));
        Assert.Equal("00:11:22:33:44:55", MacAddress.Normalize("00-11-22-33-44-55"));
        Assert.Equal("00:11:22:33:44:55", MacAddress.FromOidSuffix("20.0.17.34.51.68.85"));
        Assert.Equal("0.17.34.51.68.85", MacAddress.ToOidSuffix("00:11:22:33:44:55"));
    }

    [Fact]
    public void Config_diff_highlights_sections()
    {
        var a = "hostname SW1\ninterface Gi1/0/1\n description PC\n switchport access vlan 10\n!\nsnmp-server community x RO\n";
        var b = "hostname SW1\ninterface Gi1/0/1\n description Camera\n switchport access vlan 40\n!\nsnmp-server community x RO\nntp server 1.1.1.1\n";
        var d = TextDiff.Compare(a, b);
        var (added, removed, modified) = TextDiff.Stats(d);
        Assert.Equal(1, added); Assert.Equal(0, removed); Assert.Equal(2, modified);
        Assert.Contains(d, l => l.Kind == DiffKind.Modified && l.Section == ConfigSection.Interface);
    }

    [Fact]
    public void Redaction_removes_secrets()
    {
        var cfg = "enable secret 9 $9$abc\nusername admin privilege 15 secret 9 $9$xyz\nsnmp-server community S3cret RO\nradius-server host 1.1.1.1 key 7 0822455D0A16\nlocal-user admin password irreversible-cipher $1a$abc$\n";
        var r = Redactor.Redact(cfg);
        Assert.DoesNotContain("$9$abc", r); Assert.DoesNotContain("S3cret", r); Assert.DoesNotContain("0822455D0A16", r); Assert.DoesNotContain("$1a$abc$", r);
        Assert.Contains("snmp-server community <redacted>", r);
    }

    [Fact]
    public void Aes_protector_round_trip_and_tamper_detection()
    {
        var p = AesGcmProtector.FromPassword("correct horse", RandomNumberGenerator.GetBytes(16));
        var c = p.Protect("s3cr3t");
        Assert.Equal("s3cr3t", p.Unprotect(c));
        c[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(c));
    }

    [Fact]
    public void Role_policy()
    {
        Assert.True(RolePolicy.Can(UserRole.Administrator, Permission.ManageUsers));
        Assert.False(RolePolicy.Can(UserRole.NetworkOperator, Permission.ChangePortState));
        Assert.False(RolePolicy.Can(UserRole.ReadOnlyViewer, Permission.RunDisruptiveDiagnostics));
        Assert.True(RolePolicy.Can(UserRole.Auditor, Permission.ViewAudit));
        var u = new WindowsCurrentUser("x", UserRole.NetworkEngineer);
        Assert.False(u.Can(Permission.ChangePortState)); // read-only mode is the default
        u.ChangeModeEnabled = true;
        Assert.True(u.Can(Permission.ChangePortState));
    }

    [Fact]
    public void Csv_import()
    {
        var rows = NetEngineerPro.Discovery.DiscoveryService.ParseCsv("ip;hostname;site;building;floor;cabinet;role\n10.0.0.1;SW1;HQ;A;1;R1;Access\n;missing\n", out var errors);
        Assert.Single(rows);
        Assert.Equal("HQ", rows[0].Site);
        Assert.Single(errors);
    }
}
