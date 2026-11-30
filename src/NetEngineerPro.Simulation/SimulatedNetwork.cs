using System.Globalization;
using System.Text;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;

namespace NetEngineerPro.Simulation;

/// <summary>
/// Built-in demonstration network (spec §45). Every simulated switch answers real SNMP-style requests from an in-memory MIB
/// and real CLI commands with vendor-formatted output, so the production adapters, parsers and diagnostic engine run unchanged.
/// All simulated addresses are in 198.18.0.0/15 (RFC 2544 benchmarking range) and every record is tagged as simulated.
/// </summary>
public sealed class SimulatedNetwork
{
    public const string AddressPrefix = "198.18.";
    public static bool IsSimulatedAddress(string host) => host.StartsWith(AddressPrefix, StringComparison.Ordinal);

    public DateTime StartUtc { get; }
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
    public List<SimDevice> Devices { get; } = new();

    public SimulatedNetwork(DateTime? startUtc = null)
    {
        StartUtc = startUtc ?? DateTime.UtcNow.AddDays(-23).AddHours(-4);
        Build();
    }

    public SimDevice? Find(string host) => Devices.FirstOrDefault(d => d.Ip == host || d.Hostname.Equals(host, StringComparison.OrdinalIgnoreCase));
    public double Seconds => Math.Max(1, (Clock() - StartUtc).TotalSeconds);

    // ------------------------------------------------------------------ topology & scenarios

    void Build()
    {
        // Core — Huawei CloudEngine
        var core = Add(new SimDevice(this, "CORE-HW-01", "198.18.10.1", Vendor.Huawei, "1.3.6.1.4.1.2011.2.239.40",
            "Huawei Versatile Routing Platform Software\r\nVRP (R) software, Version 8.191 (CE6881 V200R019C10SPC800)\r\nCopyright (C) 2012-2020 Huawei Technologies Co., Ltd.\r\nHUAWEI CE6881-48S6CQ",
            "CE6881-48S6CQ", "2102351NJS10K4000123", "Head Office", "Building A", "Ground", "DC-R01"));
        for (var i = 1; i <= 24; i++) core.AddPort($"10GE1/0/{i}", 6, 10_000);
        for (var i = 1; i <= 2; i++) core.AddPort($"100GE1/0/{i}", 6, 100_000);
        core.AddLogical("MEth0/0/0", 6, 1000, up: true);
        core.AddLogical("Vlanif10", 136, 10_000, up: true);
        core.Cpu = 14; core.Mem = 41; core.Temp = 38;
        core.Vlans.AddRange(new[] { (1, "default"), (10, "MGMT"), (20, "USERS"), (30, "VOICE"), (40, "CCTV"), (50, "WIFI"), (99, "NATIVE") });

        // Distribution — Cisco Catalyst 9300 (IOS-XE)
        var dist = Add(new SimDevice(this, "DIST-CS-01", "198.18.10.2", Vendor.Cisco, "1.3.6.1.4.1.9.1.2494",
            "Cisco IOS Software [Cupertino], Catalyst L3 Switch Software (CAT9K_IOSXE), Version 17.9.4, RELEASE SOFTWARE (fc5)\r\nTechnical Support: http://www.cisco.com/techsupport",
            "C9300-24T", "FOC2341X0AB", "Head Office", "Building A", "Ground", "DC-R02") { BridgeMibOverSnmp = false });
        for (var i = 1; i <= 24; i++) dist.AddPort($"GigabitEthernet1/0/{i}", 6, 1000);
        for (var i = 1; i <= 8; i++) dist.AddPort($"TenGigabitEthernet1/1/{i}", 6, 10_000);
        dist.AddLogical("GigabitEthernet0/0", 6, 1000, up: true);
        dist.AddLogical("Vlan10", 53, 1000, up: true);
        dist.Cpu = 22; dist.Mem = 58; dist.Temp = 41; dist.Fan = 1; dist.Psu = 1;
        dist.Vlans.AddRange(new[] { (1, "default"), (10, "MGMT"), (20, "USERS"), (30, "VOICE"), (40, "CCTV"), (50, "WIFI"), (99, "NATIVE") });

        // Access — Cisco 2960X (IOS); MAC table only via CLI (per-VLAN BRIDGE-MIB not answered).
        var accCs = Add(new SimDevice(this, "ACC-CS-02", "198.18.20.2", Vendor.Cisco, "1.3.6.1.4.1.9.1.1208",
            "Cisco IOS Software, C2960X Software (C2960X-UNIVERSALK9-M), Version 15.2(7)E8, RELEASE SOFTWARE (fc3)\r\nTechnical Support: http://www.cisco.com/techsupport",
            "WS-C2960X-48FPD-L", "FCW2019A1BC", "Head Office", "Building A", "Floor 2", "IDF-2A") { BridgeMibOverSnmp = false });
        for (var i = 1; i <= 48; i++) accCs.AddPort($"GigabitEthernet1/0/{i}", 6, 1000, poe: true);
        for (var i = 1; i <= 2; i++) accCs.AddPort($"TenGigabitEthernet1/0/{i}", 6, 10_000);
        accCs.AddLogical("FastEthernet0", 6, 100, up: false);
        accCs.AddLogical("Vlan10", 53, 1000, up: true);
        accCs.Cpu = 9; accCs.Mem = 37; accCs.Temp = 36; accCs.Fan = 1; accCs.Psu = 1; accCs.PoeBudget = 740; accCs.Vlans.AddRange(new[] { (1, "default"), (10, "MGMT"), (20, "USERS"), (30, "VOICE"), (40, "CCTV") });

        // Access — Huawei S5735
        var accHw = Add(new SimDevice(this, "ACC-HW-01", "198.18.20.1", Vendor.Huawei, "1.3.6.1.4.1.2011.2.23.627",
            "S5735-L24P4S-A1\r\nHuawei Versatile Routing Platform Software\r\nVRP (R) software, Version 5.170 (S5735 V200R021C10SPC600)\r\nCopyright (C) 2000-2021 HUAWEI TECH Co., Ltd",
            "S5735-L24P4S-A1", "102284934710L9000456", "Head Office", "Building A", "Floor 1", "IDF-1A"));
        for (var i = 1; i <= 24; i++) accHw.AddPort($"GigabitEthernet0/0/{i}", 6, 1000, poe: true);
        for (var i = 1; i <= 4; i++) accHw.AddPort($"XGigabitEthernet0/0/{i}", 6, 10_000);
        accHw.AddLogical("MEth0/0/1", 6, 1000, up: false);
        accHw.AddLogical("Vlanif10", 136, 1000, up: true);
        accHw.Cpu = 11; accHw.Mem = 52; accHw.Temp = 44; accHw.PoeBudget = 400; accHw.Vlans.AddRange(new[] { (1, "default"), (10, "MGMT"), (20, "USERS"), (30, "VOICE"), (40, "CCTV"), (99, "NATIVE") });

        // Access — Aruba CX 6300M
        var accCx = Add(new SimDevice(this, "ACC-AR-01", "198.18.20.3", Vendor.Aruba, "1.3.6.1.4.1.47196.4.1.1.1.304",
            "Aruba JL659A 6300M 48SR5 CL6 PoE 4SFP56 Swch FL.10.11.1010", "JL659A", "SG0ZKN5089", "Head Office", "Building B", "Floor 1", "IDF-1B"));
        for (var i = 1; i <= 52; i++) accCx.AddPort($"1/1/{i}", 6, i > 48 ? 25_000 : 1000, poe: i <= 48);
        accCx.AddLogical("vlan1", 53, 1000, up: true);
        accCx.AddLogical("mgmt", 6, 1000, up: true);
        accCx.Temp = 39; accCx.PoeBudget = 1440; accCx.Vlans.AddRange(new[] { (1, "DEFAULT_VLAN_1"), (10, "MGMT"), (20, "USERS"), (30, "VOICE"), (50, "WIFI") });

        // Access — ArubaOS-Switch 2930F
        var acc2930 = Add(new SimDevice(this, "ACC-AR-02", "198.18.30.1", Vendor.Aruba, "1.3.6.1.4.1.11.2.3.7.11.181.21",
            "Aruba JL256A 2930F-48G-PoE+-4SFP+ Switch, revision WC.16.11.0012, ROM WC.16.01.0008 (/ws/swbuildm/rel_ukiah_qaoff/code/build/btm(swbuildm_rel_ukiah_qaoff_rel_ukiah))",
            "JL256A", "CN89HKX0QQ", "Branch Office", "Main", "Floor 1", "IDF-B1"));
        for (var i = 1; i <= 52; i++) acc2930.AddPort(i.ToString(CultureInfo.InvariantCulture), 6, i > 48 ? 10_000 : 1000, poe: i <= 48);
        acc2930.AddLogical("DEFAULT_VLAN", 53, 1000, up: true);
        acc2930.Cpu = 4; acc2930.Temp = 35; acc2930.PoeBudget = 370; acc2930.Vlans.AddRange(new[] { (1, "DEFAULT_VLAN"), (20, "USERS"), (30, "VOICE"), (40, "CCTV") });

        // Access — NETGEAR M4300
        var accNg = Add(new SimDevice(this, "ACC-NG-01", "198.18.30.2", Vendor.Netgear, "1.3.6.1.4.1.4526.100.4.36",
            "M4300-52G-PoE+ ProSAFE 48-port 1G PoE+ and 2-port 10GBASE-T and 2-port 10G SFP+, 12.0.17.10, B1.0.0.9", "M4300-52G-PoE+", "4KD1855P00123", "Branch Office", "Main", "Floor 2", "IDF-B2"));
        for (var i = 1; i <= 52; i++) accNg.AddPort($"1/0/{i}", 6, i > 48 ? 10_000 : 1000, poe: i <= 48);
        accNg.AddLogical("4/1", 53, 1000, up: true);
        accNg.Temp = 42; accNg.PoeBudget = 480; accNg.Vlans.AddRange(new[] { (1, "default"), (20, "USERS"), (30, "VOICE"), (40, "CCTV") });

        // Offline smart switch and an access switch whose credentials are wrong.
        Add(new SimDevice(this, "ACC-NG-02", "198.18.30.3", Vendor.Netgear, "1.3.6.1.4.1.4526.100.4.10", "GS724TPv2 24-Port Gigabit Smart Managed Pro Switch", "GS724TPv2", "", "Branch Office", "Main", "Floor 3", "IDF-B3") { Offline = true });
        Add(new SimDevice(this, "ACC-AR-03", "198.18.30.4", Vendor.Aruba, "1.3.6.1.4.1.11.2.3.7.11.181.21",
            "Aruba JL256A 2930F-48G-PoE+-4SFP+ Switch, revision WC.16.11.0012", "JL256A", "CN89HKX0QR", "Branch Office", "Main", "Floor 3", "IDF-B3") { RejectCredentials = true });

        // ---------------- links (LLDP both ways) and uplinks
        Link(core, "10GE1/0/1", dist, "TenGigabitEthernet1/1/1", 9_200_000_000, 4_100_000_000);
        Link(core, "10GE1/0/2", accHw, "XGigabitEthernet0/0/1", 1_900_000_000, 420_000_000);
        Link(core, "10GE1/0/3", accCx, "1/1/49", 2_400_000_000, 610_000_000);
        Link(dist, "TenGigabitEthernet1/1/3", accCs, "TenGigabitEthernet1/0/1", 3_100_000_000, 800_000_000);
        Link(dist, "TenGigabitEthernet1/1/4", acc2930, "49", 1_200_000_000, 300_000_000);
        Link(dist, "TenGigabitEthernet1/1/5", accNg, "1/0/51", 2_200_000_000, 520_000_000);
        Link(accCx, "1/1/50", acc2930, "50", 1000, 1000); // redundant path, blocked by STP on 2930F
        acc2930.Port("50").Stp = 2;

        foreach (var d in new[] { core, dist })
            foreach (var p in d.Ports.Where(p => p.Neighbor != null)) { p.Mode = SwitchportMode.Trunk; p.Native = 99; p.Allowed = "10,20,30,40,50,99"; }
        foreach (var d in new[] { accCs, accHw, accCx, acc2930, accNg })
            foreach (var p in d.Ports.Where(p => p.Neighbor != null)) { p.Mode = SwitchportMode.Trunk; p.Native = 99; p.Allowed = "10,20,30,40,50,99"; }

        // Weak optical signal on the core ↔ ACC-HW-01 fiber (still up, below the warning threshold).
        var weak = accHw.Port("XGigabitEthernet0/0/1"); weak.Sfp = true; weak.Rx = -14.9; weak.Tx = -2.4; weak.RxWarn = -14.0; weak.RxAlarm = -18.0; weak.SfpTemp = 41.5;
        // Fiber with no light: DIST Te1/1/2 → link to ACC-NG-02 (offline building)
        var dead = dist.Port("TenGigabitEthernet1/1/2"); dead.Up = false; dead.Sfp = true; dead.Rx = -40.0; dead.Tx = -2.1; dead.RxWarn = -14.4; dead.RxAlarm = -17.9; dead.EverUp = true; dead.Desc = "Uplink ACC-NG-02 (Floor 3)"; dead.Uplink = true;
        // Native VLAN mismatch: DIST ↔ ACC-CS-02 trunk
        dist.Port("TenGigabitEthernet1/1/3").Native = 1;
        // Uplink congestion
        dist.Port("TenGigabitEthernet1/1/1").InBps = 9_350_000_000;

        // ---------------- edge ports and scenarios
        var rnd = new Random(42);
        void Endpoints(SimDevice d, IEnumerable<string> ports, int vlan, string kind, double poeW = 0)
        {
            foreach (var pn in ports)
            {
                var p = d.Port(pn);
                p.Up = true; p.EverUp = true; p.Mode = SwitchportMode.Access; p.Access = vlan;
                p.InBps = rnd.Next(200_000, 40_000_000); p.OutBps = rnd.Next(500_000, 90_000_000);
                var mac = $"{Oui(kind)}:{rnd.Next(256):x2}:{rnd.Next(256):x2}:{rnd.Next(256):x2}";
                p.Macs.Add((mac, vlan, $"10.{vlan}.{d.Ip.Split('.')[2]}.{rnd.Next(10, 250)}", kind));
                if (poeW > 0 && p.Poe) { p.PoeW = poeW; p.PoeState = 3; }
                p.Desc = kind switch { "PC" => $"User PC", "Phone" => "IP Phone", "Camera" => "IP Camera", "AP" => "Wireless AP", "Printer" => "Printer", _ => kind };
            }
        }
        Endpoints(accHw, Range("GigabitEthernet0/0/", 1, 4), 20, "PC");
        Endpoints(accHw, Range("GigabitEthernet0/0/", 9, 11), 40, "Camera", 6.2);
        Endpoints(accHw, Range("GigabitEthernet0/0/", 13, 16), 30, "Phone", 3.9);
        Endpoints(accCs, Range("GigabitEthernet1/0/", 1, 8), 20, "PC");
        Endpoints(accCs, Range("GigabitEthernet1/0/", 15, 22), 30, "Phone", 4.1);
        Endpoints(accCs, Range("GigabitEthernet1/0/", 30, 33), 50, "AP", 13.8);
        Endpoints(accCx, Range("1/1/", 1, 20), 20, "PC");
        Endpoints(accCx, Range("1/1/", 21, 28), 50, "AP", 15.2);
        Endpoints(acc2930, Range("", 1, 12), 20, "PC");
        Endpoints(acc2930, Range("", 13, 18), 40, "Camera", 5.8);
        Endpoints(accNg, Range("1/0/", 1, 14), 20, "PC");
        Endpoints(accNg, Range("1/0/", 20, 24), 20, "Printer");
        Endpoints(dist, Range("GigabitEthernet1/0/", 1, 6), 10, "Server");

        // 1) Disconnected cable at the patch panel (all pairs open ≈1 m): ACC-HW-01 Gi0/0/5
        var s1 = accHw.Port("GigabitEthernet0/0/5"); s1.EverUp = true; s1.DownFor = TimeSpan.FromHours(3); s1.HistMac = ("00:1b:21:5a:0c:01", 20, "PC"); s1.Desc = "Finance PC";
        s1.Tdr = new[] { (CablePairStatus.Open, 1.0), (CablePairStatus.Open, 1.0), (CablePairStatus.Open, 1.0), (CablePairStatus.Open, 1.0) };
        // 2) Open cable path at 23 m (spec example): ACC-HW-01 Gi0/0/17
        var s2 = accHw.Port("GigabitEthernet0/0/17"); s2.EverUp = true; s2.DownFor = TimeSpan.FromHours(26); s2.HistMac = ("00:50:56:a1:22:17", 20, "PC"); s2.Desc = "Meeting room 2";
        s2.Tdr = new[] { (CablePairStatus.Open, 23.0), (CablePairStatus.Open, 23.0), (CablePairStatus.Open, 23.0), (CablePairStatus.Open, 23.0) };
        // 3) Healthy cable test with inactive endpoint: ACC-HW-01 Gi0/0/8
        var s3 = accHw.Port("GigabitEthernet0/0/8"); s3.EverUp = true; s3.DownFor = TimeSpan.FromDays(2); s3.HistMac = ("3c:52:82:11:08:08", 20, "PC"); s3.Desc = "Reception PC";
        s3.Tdr = new[] { (CablePairStatus.Normal, 18.0), (CablePairStatus.Normal, 18.0), (CablePairStatus.Normal, 18.0), (CablePairStatus.Normal, 18.0) };
        // 4) Shorted pair B at 41 m: ACC-CS-02 Gi1/0/9
        var s4 = accCs.Port("GigabitEthernet1/0/9"); s4.EverUp = true; s4.DownFor = TimeSpan.FromHours(5); s4.HistMac = ("00:21:cc:6d:09:09", 20, "PC"); s4.Desc = "HR PC";
        s4.Tdr = new[] { (CablePairStatus.Normal, 41.0), (CablePairStatus.Short, 41.0), (CablePairStatus.Normal, 41.0), (CablePairStatus.Normal, 41.0) };
        // 5) Suspected defective switch port: ACC-CS-02 Gi1/0/14 down, cable normal, far end (ACC-NG-01 1/0/48) up and still hearing our LLDP.
        var s5 = accCs.Port("GigabitEthernet1/0/14"); s5.EverUp = true; s5.DownFor = TimeSpan.FromHours(9); s5.Desc = "Link to ACC-NG-01 1/0/48";
        s5.Tdr = new[] { (CablePairStatus.Normal, 35.0), (CablePairStatus.Normal, 35.0), (CablePairStatus.Normal, 35.0), (CablePairStatus.Normal, 35.0) };
        var far = accNg.Port("1/0/48"); far.Up = true; far.EverUp = true; far.Mode = SwitchportMode.Access; far.Access = 20; far.Neighbor = (accCs, s5); far.Desc = "Link to ACC-CS-02 Gi1/0/14";
        // 6) High CRC errors: ACC-NG-01 1/0/10 (up)
        var s6 = accNg.Port("1/0/10"); s6.CrcPerSecond = 2.1;
        // 7) Link flapping: ACC-HW-01 Gi0/0/12
        var s7 = accHw.Port("GigabitEthernet0/0/12"); s7.EverUp = true; s7.Flapping = true; s7.Mode = SwitchportMode.Access; s7.Access = 20; s7.Desc = "Printer room";
        s7.Macs.Add(("00:80:77:4c:12:12", 20, "10.20.20.112", "Printer"));
        // 8) PoE overload/fault: ACC-AR-02 port 7
        var s8 = acc2930.Port("7"); s8.PoeState = 4; s8.Up = false; s8.EverUp = true; s8.DownFor = TimeSpan.FromMinutes(40); s8.Desc = "PTZ camera"; s8.HistMac = ("00:12:12:aa:07:07", 40, "Camera");
        // 9) VLAN problem: access port assigned to VLAN 230 which does not exist (ACC-AR-01 1/1/30)
        var s9 = accCx.Port("1/1/30"); s9.Up = true; s9.EverUp = true; s9.Mode = SwitchportMode.Access; s9.Access = 230; s9.Desc = "New lab PC";
        s9.Macs.Add(("f8:b4:6a:30:30:30", 230, "", "PC"));
        // 10) Administratively disabled ports and an err-disabled port (port-security violation)
        accCs.Port("GigabitEthernet1/0/40").Admin = false; accCs.Port("GigabitEthernet1/0/41").Admin = false;
        var s10 = accCs.Port("GigabitEthernet1/0/24"); s10.ErrDisabled = "psecure-violation"; s10.EverUp = true; s10.DownFor = TimeSpan.FromHours(1); s10.Desc = "Visitor desk";
        // 11) Recently disconnected endpoint (laptop taken home) — must not be offered as available
        var s11 = accCx.Port("1/1/35"); s11.EverUp = true; s11.DownFor = TimeSpan.FromHours(14); s11.HistMac = ("a4:83:e7:35:35:35", 20, "Laptop");
        // 12) Reserved spare
        accNg.Port("1/0/40").ReservedFor = "New CCTV camera (ticket INC-1042)";
        // 13) Duplex/speed: ACC-AR-02 port 22 negotiated 100 Mb/s with a gigabit neighbor (possible bad pair)
        var s13 = acc2930.Port("22"); s13.Up = true; s13.EverUp = true; s13.Speed = 100; s13.Mode = SwitchportMode.Access; s13.Access = 20; s13.Desc = "Accounting PC";
        s13.Macs.Add(("d0:94:66:22:22:22", 20, "10.20.30.122", "PC")); s13.LldpPlatform = "Intel(R) Ethernet Connection I219-LM 1000BASE-T";
        // PoE budget pressure on ACC-HW-01
        accHw.PoeUsedExtra = 310;
    }

    static IEnumerable<string> Range(string prefix, int from, int to) => Enumerable.Range(from, to - from + 1).Select(i => prefix + i.ToString(CultureInfo.InvariantCulture));

    static string Oui(string kind) => kind switch
    {
        // Locally administered prefixes (x2/x6/xa/xe): simulated endpoints never collide with real vendor OUIs.
        "Camera" => "02:c0:a1", "Phone" => "02:b0:01", "AP" => "02:a0:5b", "Printer" => "02:80:77", "Server" => "02:5e:00", _ => "02:1a:2b",
    };

    SimDevice Add(SimDevice d) { Devices.Add(d); return d; }

    static void Link(SimDevice a, string pa, SimDevice b, string pb, double aOutBps, double bOutBps)
    {
        var x = a.Port(pa); var y = b.Port(pb);
        x.Up = y.Up = true; x.EverUp = y.EverUp = true; x.Uplink = y.Uplink = true;
        x.Neighbor = (b, y); y.Neighbor = (a, x);
        x.OutBps = aOutBps; x.InBps = bOutBps; y.OutBps = bOutBps; y.InBps = aOutBps;
        x.Desc = $"Uplink {b.Hostname} {pb}"; y.Desc = $"Uplink {a.Hostname} {pa}";
        if (x.Sfp == false && x.Speed >= 10_000) { x.Sfp = true; x.Rx = -3.1; x.Tx = -2.2; x.RxWarn = -14.0; x.RxAlarm = -18.0; x.SfpTemp = 34; }
        if (y.Sfp == false && y.Speed >= 10_000) { y.Sfp = true; y.Rx = -3.4; y.Tx = -2.0; y.RxWarn = -14.0; y.RxAlarm = -18.0; y.SfpTemp = 36; }
    }
}

public sealed class SimPort
{
    public int IfIndex;
    public string Name = "";
    public int IfType = 6;
    public long Speed;
    public bool Physical = true;
    public bool Poe;
    public bool Admin = true;
    public bool Up;
    public bool EverUp;
    public TimeSpan DownFor = TimeSpan.FromDays(30);
    public string Desc = "";
    public bool Uplink;
    public double InBps, OutBps;
    public double CrcPerSecond;
    public bool Flapping;
    public string ErrDisabled = "";
    public SwitchportMode Mode = SwitchportMode.Access;
    public int Access = 1, Native = 1;
    public string Allowed = "";
    public int Stp = 5;
    public (SimDevice Device, SimPort Port)? Neighbor;
    public string LldpPlatform = "";
    public List<(string Mac, int Vlan, string Ip, string Kind)> Macs = new();
    public (string Mac, int Vlan, string Kind)? HistMac;
    public (CablePairStatus Status, double Meters)[]? Tdr;
    public int PoeState = 2;  // pethPsePortDetectionStatus
    public double PoeW;
    public bool Sfp;
    public double? Rx, Tx, RxWarn, RxAlarm, SfpTemp;
    public string ReservedFor = "";

    public bool OperUp(SimulatedNetwork net)
    {
        if (!Admin || ErrDisabled.Length > 0) return false;
        if (Flapping) return (int)(net.Seconds / 75) % 2 == 0;
        return Up;
    }
}

public sealed class SimDevice
{
    public SimulatedNetwork Net { get; }
    public string Hostname { get; }
    public string Ip { get; }
    public Vendor Vendor { get; }
    public string SysObjectId { get; }
    public string SysDescr { get; }
    public string Model { get; }
    public string Serial { get; }
    public string Site { get; }
    public string Building { get; }
    public string Floor { get; }
    public string Cabinet { get; }
    public List<SimPort> Ports { get; } = new();
    public List<(int Id, string Name)> Vlans { get; } = new();
    public bool Offline { get; init; }
    public bool RejectCredentials { get; init; }
    public bool BridgeMibOverSnmp { get; init; } = true;
    public double? Cpu, Mem, Temp;
    public int? Fan, Psu;
    public double PoeBudget;
    public double PoeUsedExtra;
    public string Mac { get; }

    public SimDevice(SimulatedNetwork net, string host, string ip, Vendor v, string oid, string descr, string model, string serial, string site, string building, string floor, string cabinet)
    {
        Net = net; Hostname = host; Ip = ip; Vendor = v; SysObjectId = oid; SysDescr = descr; Model = model; Serial = serial; Site = site; Building = building; Floor = floor; Cabinet = cabinet;
        var h = Math.Abs(host.GetHashCode()) & 0xFFFFFF;
        Mac = $"02:00:5e:{(h >> 16) & 0xFF:x2}:{(h >> 8) & 0xFF:x2}:{h & 0xFF:x2}";
    }

    public SimPort AddPort(string name, int ifType, long speed, bool poe = false)
    {
        var p = new SimPort { IfIndex = Ports.Count + 1, Name = name, IfType = ifType, Speed = speed, Poe = poe };
        Ports.Add(p);
        return p;
    }

    public SimPort AddLogical(string name, int ifType, long speed, bool up)
    {
        var p = AddPort(name, ifType, speed);
        p.Physical = false; p.Up = up; p.EverUp = up;
        return p;
    }

    public SimPort Port(string name) => Ports.First(p => p.Name == name);

    public double PoeUsed => Ports.Where(p => p.Poe && p.PoeState == 3).Sum(p => p.PoeW) + PoeUsedExtra;
}
