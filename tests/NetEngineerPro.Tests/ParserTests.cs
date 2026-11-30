using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Vendors;
using NetEngineerPro.Vendors.Aruba;
using NetEngineerPro.Vendors.Cisco;
using NetEngineerPro.Vendors.Huawei;
using NetEngineerPro.Vendors.Netgear;
using Xunit;

namespace NetEngineerPro.Tests;

/// <summary>Vendor detection and CLI parsers tested against recorded, sanitized output samples.</summary>
public class ParserTests
{
    static readonly Device Dev = new() { Hostname = "SW1" };
    static Port Rj(string n) => new() { Name = n, IfIndex = 5, MediaType = PortMediaType.Rj45 };

    [Fact]
    public void Detects_all_four_manufacturers_and_rejects_others()
    {
        var reg = new VendorRegistry(new IVendorAdapter[] { new HuaweiAdapter(), new CiscoAdapter(), new ArubaAdapter(), new NetgearAdapter() });
        Assert.Equal(Vendor.Huawei, reg.Detect("1.3.6.1.4.1.2011.2.23.627", "S5735-L24P4S-A1\r\nHuawei Versatile Routing Platform Software")!.Value.Adapter.Vendor);
        Assert.Equal("CloudEngine (VRP)", reg.Detect("1.3.6.1.4.1.2011.2.239.40", "Huawei Versatile Routing Platform Software VRP (R) software, Version 8.191 (CE6881 V200R019C10SPC800)")!.Value.Match.Family);
        Assert.Equal(CiscoAdapter.FamilyIosXe, reg.Detect("1.3.6.1.4.1.9.1.2494", "Cisco IOS Software [Cupertino], Catalyst L3 Switch Software (CAT9K_IOSXE), Version 17.9.4")!.Value.Match.Family);
        Assert.Equal(CiscoAdapter.FamilyIos, reg.Detect("1.3.6.1.4.1.9.1.1208", "Cisco IOS Software, C2960X Software (C2960X-UNIVERSALK9-M), Version 15.2(7)E8")!.Value.Match.Family);
        Assert.Equal(CiscoAdapter.FamilyNxos, reg.Detect("1.3.6.1.4.1.9.12.3.1.3.1812", "Cisco NX-OS(tm) n9000, Software (n9000-dk9), Version 9.3(8)")!.Value.Match.Family);
        Assert.Equal(CiscoAdapter.FamilyCbs, reg.Detect("1.3.6.1.4.1.9.6.1.95.24.5", "CBS350-24P-4G 24-Port Gigabit PoE Managed Switch")!.Value.Match.Family);
        Assert.Equal(ArubaAdapter.FamilyCx, reg.Detect("1.3.6.1.4.1.47196.4.1.1.1.304", "Aruba JL659A 6300M 48SR5 CL6 PoE 4SFP56 Swch FL.10.11.1010")!.Value.Match.Family);
        Assert.Equal(ArubaAdapter.FamilyAos, reg.Detect("1.3.6.1.4.1.11.2.3.7.11.181.21", "Aruba JL256A 2930F-48G-PoE+-4SFP+ Switch, revision WC.16.11.0012, ROM WC.16.01.0008")!.Value.Match.Family);
        Assert.Equal(ArubaAdapter.FamilyAos, reg.Detect("1.3.6.1.4.1.11.2.3.7.11.62", "ProCurve J9028B Switch 1800-24G, PB.03.04")!.Value.Match.Family);
        Assert.Equal(NetgearAdapter.FamilyFully, reg.Detect("1.3.6.1.4.1.4526.100.4.36", "M4300-52G-PoE+ ProSAFE 48-port 1G PoE+ and 2-port 10GBASE-T and 2-port 10G SFP+")!.Value.Match.Family);
        Assert.Equal(NetgearAdapter.FamilySmart, reg.Detect("1.3.6.1.4.1.4526.100.4.10", "GS724TPv2 24-Port Gigabit Smart Managed Pro Switch")!.Value.Match.Family);
        Assert.Null(reg.Detect("1.3.6.1.4.1.2636.1.1.1.2.31", "Juniper Networks, Inc. ex2200-24t-4g Ethernet Switch, kernel JUNOS 12.3R12.4"));
        Assert.Null(reg.Detect("1.3.6.1.4.1.25506.11.1.123", "H3C Comware Platform Software"));
    }

    [Fact]
    public void Cisco_tdr_short_pair_with_distance()
    {
        const string raw = @"TDR test last run on: March 01 00:07:20

Interface Speed Local pair Pair length        Remote pair Pair status
--------- ----- ---------- ------------------ ----------- --------------------
Gi1/0/9   auto  Pair A     41   +/- 4  meters N/A         Normal
                Pair B     41   +/- 4  meters N/A         Short
                Pair C     41   +/- 4  meters N/A         Normal
                Pair D     41   +/- 4  meters N/A         Normal
";
        var r = new CiscoAdapter().ParseCableTest(raw, Dev, Rj("GigabitEthernet1/0/9"));
        Assert.True(r.Completed);
        Assert.Equal(4, r.Pairs.Count);
        Assert.Equal(CablePairStatus.Short, r.Pairs[1].Status);
        Assert.Equal(41, r.Pairs[1].FaultDistanceMeters);
        Assert.Equal(4, r.Pairs[1].AccuracyMeters);
        Assert.Equal(41, r.CableLengthMeters);
    }

    [Fact]
    public void Cisco_tdr_up_link_with_remote_pairs()
    {
        const string raw = @"Interface Speed Local pair Pair length        Remote pair Pair status
--------- ----- ---------- ------------------ ----------- --------------------
Gi1/0/2   1000M Pair A     3    +/- 1  meters Pair A      Normal
                Pair B     3    +/- 1  meters Pair B      Normal
                Pair C     3    +/- 1  meters Pair C      Normal
                Pair D     3    +/- 1  meters Pair D      Normal";
        var r = new CiscoAdapter().ParseCableTest(raw, Dev, Rj("GigabitEthernet1/0/2"));
        Assert.True(r.AllPairs(CablePairStatus.Normal));
        Assert.Equal(3, r.CableLengthMeters);
    }

    [Fact]
    public void Cisco_tdr_not_completed_is_not_a_result()
    {
        const string raw = "Gi1/0/3   auto  Pair A     N/A               N/A         Not Completed\n                Pair B     N/A               N/A         Not Completed";
        var r = new CiscoAdapter().ParseCableTest(raw, Dev, Rj("GigabitEthernet1/0/3"));
        Assert.False(r.Completed);
    }

    [Fact]
    public void Huawei_vct_open_pairs()
    {
        const string raw = @"[SW1-GigabitEthernet0/0/17]virtual-cable-test
Warning: The command will stop service for a while. Continue? [Y/N]:Y
Info: This operation may take a few seconds. Please wait for a moment....done.
Pair A length: 23meter(s)
Pair B length: 23meter(s)
Pair C length: 23meter(s)
Pair D length: 23meter(s)
Pair A state: Open
Pair B state: Open
Pair C state: Open
Pair D state: Open
Info: The test result is only for reference.";
        var r = new HuaweiAdapter().ParseCableTest(raw, Dev, Rj("GigabitEthernet0/0/17"));
        Assert.True(r.Completed);
        Assert.True(r.AllPairs(CablePairStatus.Open));
        Assert.Equal(23, r.Pairs[0].FaultDistanceMeters);
        Assert.Null(r.CableLengthMeters);
    }

    [Fact]
    public void Huawei_vct_ok()
    {
        var raw = "Pair A length: 6meter(s)\nPair B length: 6meter(s)\nPair C length: 7meter(s)\nPair D length: 6meter(s)\nPair A state: Ok\nPair B state: Ok\nPair C state: Ok\nPair D state: Ok";
        var r = new HuaweiAdapter().ParseCableTest(raw, Dev, Rj("GigabitEthernet0/0/1"));
        Assert.True(r.AllPairs(CablePairStatus.Normal));
        Assert.Equal(7, r.CableLengthMeters);
    }

    [Fact]
    public void Netgear_cablestatus()
    {
        var open = new NetgearAdapter().ParseCableTest("Cable Status................................... Open\nFailure Location............................... 12m\n", Dev, Rj("1/0/4"));
        Assert.Equal(CablePairStatus.Open, open.Pairs[0].Status);
        Assert.Equal(12, open.Pairs[0].FaultDistanceMeters);
        var ok = new NetgearAdapter().ParseCableTest("Cable Status................................... Normal\nCable Length................................... 30m\n", Dev, Rj("1/0/4"));
        Assert.Equal(CablePairStatus.Normal, ok.Pairs[0].Status);
        Assert.Equal(30, ok.CableLengthMeters);
    }

    [Fact]
    public void Unsupported_diagnostics_are_reported_not_invented()
    {
        var aruba = new ArubaAdapter();
        var dev = new Device { SysObjectId = "1.3.6.1.4.1.47196.4.1.1.1.304", SysDescr = "Aruba JL659A 6300M FL.10.11.1010", Vendor = Vendor.Aruba };
        var s = aruba.GetCableTestSupport(dev, Rj("1/1/5"));
        Assert.False(s.CanRun);
        Assert.Equal(CapabilityLevel.NotYetVerified, s.Level);
        Assert.True(s.ManualInstructions.Count > 0);
        var fiber = new CiscoAdapter().GetCableTestSupport(new Device { SysDescr = "Cisco IOS Software, C2960X", SysObjectId = "1.3.6.1.4.1.9.1.1208" }, new Port { Name = "Te1/0/1", MediaType = PortMediaType.SfpPlus });
        Assert.Equal(CapabilityLevel.NotSupported, fiber.Level);
        var smart = new NetgearAdapter().GetCableTestSupport(new Device { SysDescr = "GS724TPv2 Smart Managed Pro", SysObjectId = "1.3.6.1.4.1.4526.100.4.10" }, Rj("g5"));
        Assert.Equal(CapabilityLevel.NotSupported, smart.Level);
    }

    [Fact]
    public void Cisco_port_detail_errdisable_and_transceiver()
    {
        var a = new CiscoAdapter();
        var port = new Port { Name = "GigabitEthernet1/0/24" };
        var d = a.ParsePortDetail(new[]
        {
            ("show interfaces GigabitEthernet1/0/24 status", "\nPort      Name               Status       Vlan       Duplex  Speed Type\nGi1/0/24  Visitor desk       err-disabled 20           auto   auto 10/100/1000BaseTX\n"),
            ("show logging | include 1/0/24", "Nov 30 09:12:01: %PM-4-ERR_DISABLE: psecure-violation error detected on Gi1/0/24, putting Gi1/0/24 in err-disable state\n"),
        }, port);
        Assert.True(d.ErrDisabled);
        Assert.Equal("psecure-violation", d.ErrDisabledReason);
        var te = a.ParsePortDetail(new[] { ("show interfaces Te1/1/2 transceiver", "Port       (Celsius)    (Volts)  (mA)      (dBm)     (dBm)\n---------  -----------  -------  --------  --------  --------\nTe1/1/2      33.2       3.27       6.1      -2.1     -40.0 --\n") }, new Port { Name = "TenGigabitEthernet1/1/2" });
        Assert.Equal(-40.0, te.RxPowerDbm);
        Assert.Equal(-2.1, te.TxPowerDbm);
    }

    [Fact]
    public void Cisco_mac_table_cli_fallback()
    {
        var s = new DeviceSnapshot();
        s.Ports.Add(new Port { IfIndex = 1, Name = "GigabitEthernet1/0/1", IsPhysical = true });
        s.Ports.Add(new Port { IfIndex = 2, Name = "GigabitEthernet1/0/2", IsPhysical = true });
        CiscoAdapter.ParseMacTable("Vlan    Mac Address       Type        Ports\n----    -----------       --------    -----\n  20    0011.2233.4455    DYNAMIC     Gi1/0/1\n  30    0011.2233.4466    DYNAMIC     Gi1/0/2\n", s);
        Assert.Equal(2, s.Macs.Count);
        Assert.Equal("00:11:22:33:44:55", s.Macs[0].Mac);
        Assert.Equal(20, s.Macs[0].Vlan);
    }

    [Fact]
    public void Change_plans_use_vendor_syntax_and_sanitize_input()
    {
        var p = new Port { Name = "GigabitEthernet0/0/3", Alias = "old" };
        var hw = new HuaweiAdapter().PlanPortAdminState(new Device(), p, false)!;
        Assert.Contains("shutdown", hw.Preview);
        Assert.Contains("system-view", hw.Preview);
        Assert.Contains("undo shutdown", string.Join("\n", hw.RollbackSteps.Select(s => s.Command)));
        var cs = new CiscoAdapter().PlanPortDescription(new Device(), new Port { Name = "Gi1/0/1" }, "Camera \"lobby\" | evil?")!;
        Assert.Contains("description Camera lobby  evil", cs.Preview);
        Assert.DoesNotContain("|", cs.Preview);
    }

    [Fact]
    public void Compatibility_database_is_per_family()
    {
        var reg = new VendorRegistry(new IVendorAdapter[] { new HuaweiAdapter(), new CiscoAdapter(), new ArubaAdapter(), new NetgearAdapter() });
        var s5735 = new Device { Vendor = Vendor.Huawei, Model = "S5735-L24P4S-A1", SysObjectId = "1.3.6.1.4.1.2011.2.23.627", SysDescr = "Huawei VRP S5735" };
        var s1720 = new Device { Vendor = Vendor.Huawei, Model = "S1720-28GWR-4P", SysObjectId = "1.3.6.1.4.1.2011.2.23.400", SysDescr = "Huawei VRP S1720" };
        Assert.Equal(CapabilityLevel.FullySupported, reg.Capability(s5735, Capability.Tdr));
        Assert.Equal(CapabilityLevel.NotYetVerified, reg.Capability(s1720, Capability.Tdr));
        Assert.All(reg.AllCompatibility, e => Assert.False(e.HardwareVerified));
    }
}
