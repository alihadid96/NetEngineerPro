using System.Globalization;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;

namespace NetEngineerPro.Simulation;

/// <summary>Compares dotted OIDs arc by arc (1.3.6.1.2 &lt; 1.3.6.1.10).</summary>
public sealed class OidComparer : IComparer<string>
{
    public static readonly OidComparer Instance = new();
    public int Compare(string? x, string? y)
    {
        var a = (x ?? "").Split('.'); var b = (y ?? "").Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var c = long.Parse(a[i], CultureInfo.InvariantCulture).CompareTo(long.Parse(b[i], CultureInfo.InvariantCulture));
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }
}

/// <summary>An SNMP agent for one simulated switch, built from standard and vendor MIB objects.</summary>
public sealed class SimSnmpAgent : ISnmpTransport
{
    readonly SimDevice _d;
    readonly SortedList<string, Func<SnmpValue>> _mib = new(OidComparer.Instance);
    SimulatedNetwork Net => _d.Net;
    public string Host => _d.Ip;

    public SimSnmpAgent(SimDevice d) { _d = d; Build(); }

    public Task<SnmpValue> GetAsync(string oid, CancellationToken ct = default)
    {
        Check();
        return Task.FromResult(_mib.TryGetValue(oid.TrimStart('.'), out var f) ? f() : SnmpValue.NoSuchObject);
    }

    public async Task<IReadOnlyList<SnmpVarBind>> GetManyAsync(IReadOnlyList<string> oids, CancellationToken ct = default)
    {
        var list = new List<SnmpVarBind>();
        foreach (var o in oids) list.Add(new SnmpVarBind(o, await GetAsync(o, ct).ConfigureAwait(false)));
        return list;
    }

    public Task<IReadOnlyList<SnmpVarBind>> WalkAsync(string rootOid, CancellationToken ct = default)
    {
        Check();
        var root = rootOid.TrimStart('.') + ".";
        IReadOnlyList<SnmpVarBind> r = _mib.Where(kv => kv.Key.StartsWith(root, StringComparison.Ordinal)).Select(kv => new SnmpVarBind(kv.Key, kv.Value())).ToList();
        return Task.FromResult(r);
    }

    public Task SetAsync(string oid, SnmpValue value, CancellationToken ct = default) => throw new SnmpException(SnmpErrorKind.ProtocolError, "Simulated agent is read-only (notWritable).");

    void Check()
    {
        if (_d.Offline) throw new SnmpException(SnmpErrorKind.Timeout, $"No SNMP response from {_d.Ip} (simulated: switch offline).");
        if (_d.RejectCredentials) throw new SnmpException(SnmpErrorKind.AuthenticationFailed, "SNMPv3 report usmStatsWrongDigests (simulated: wrong authentication key).");
    }

    public void Dispose() { }

    void Set(string oid, Func<SnmpValue> v) => _mib[oid] = v;
    void Set(string oid, SnmpValue v) => _mib[oid] = () => v;

    ulong Ticks => (ulong)(Net.Seconds * 100);

    void Build()
    {
        if (_d.Offline) return;
        Set(Oids.SysDescr, SnmpValue.Str(_d.SysDescr));
        Set(Oids.SysObjectId, SnmpValue.Oid(_d.SysObjectId));
        Set(Oids.SysUpTime, () => SnmpValue.Ticks(Ticks));
        Set(Oids.SysContact, SnmpValue.Str("noc@example.invalid"));
        Set(Oids.SysName, SnmpValue.Str(_d.Hostname));
        Set(Oids.SysLocation, SnmpValue.Str($"{_d.Site}, {_d.Building}, {_d.Floor}, {_d.Cabinet}"));

        foreach (var p in _d.Ports) BuildInterface(p);
        BuildEntity();
        BuildBridge();
        BuildLldp();
        BuildArp();
        BuildPoe();
        BuildVendorHealth();
    }

    void BuildInterface(SimPort p)
    {
        var i = p.IfIndex.ToString(CultureInfo.InvariantCulture);
        Set($"{Oids.IfDescr}.{i}", SnmpValue.Str(p.Name));
        Set($"{Oids.IfType}.{i}", SnmpValue.Int(p.IfType));
        Set($"{Oids.IfMtu}.{i}", SnmpValue.Int(_d.Vendor == Vendor.Huawei ? 9216 : 1500));
        Set($"{Oids.IfSpeed}.{i}", () => SnmpValue.Gauge((ulong)Math.Min(uint.MaxValue, Speed(p) * 1_000_000L)));
        Set($"{Oids.IfHighSpeed}.{i}", () => SnmpValue.Gauge((ulong)Speed(p)));
        Set($"{Oids.IfPhysAddress}.{i}", SnmpValue.Raw(MacBytes(_d.Mac, p.IfIndex)));
        Set($"{Oids.IfAdminStatus}.{i}", () => SnmpValue.Int(p.Admin ? 1 : 2));
        Set($"{Oids.IfOperStatus}.{i}", () => SnmpValue.Int(p.OperUp(Net) ? 1 : 2));
        Set($"{Oids.IfLastChange}.{i}", () => SnmpValue.Ticks(LastChange(p)));
        Set($"{Oids.IfName}.{i}", SnmpValue.Str(p.Name));
        Set($"{Oids.IfAlias}.{i}", SnmpValue.Str(p.Desc));
        Set($"{Oids.IfHCInOctets}.{i}", () => SnmpValue.C64(Octets(p, p.InBps)));
        Set($"{Oids.IfHCOutOctets}.{i}", () => SnmpValue.C64(Octets(p, p.OutBps)));
        Set($"{Oids.IfHCInUcastPkts}.{i}", () => SnmpValue.C64(Octets(p, p.InBps) / 700));
        Set($"{Oids.IfInOctets}.{i}", () => SnmpValue.C32(Octets(p, p.InBps) & uint.MaxValue));
        Set($"{Oids.IfOutOctets}.{i}", () => SnmpValue.C32(Octets(p, p.OutBps) & uint.MaxValue));
        Set($"{Oids.IfInErrors}.{i}", () => SnmpValue.C32(Crc(p) + (ulong)(p.CrcPerSecond > 0 ? Net.Seconds * 0.05 : 0)));
        Set($"{Oids.IfOutErrors}.{i}", SnmpValue.C32(0));
        Set($"{Oids.IfInDiscards}.{i}", () => SnmpValue.C32(p.Uplink ? (ulong)(Net.Seconds * (p.InBps > 9e9 ? 40 : 0.01)) : 0));
        Set($"{Oids.IfOutDiscards}.{i}", SnmpValue.C32(0));
        Set($"{Oids.IfInBroadcastPkts}.{i}", () => SnmpValue.C64(Octets(p, p.InBps) / 90_000));
        Set($"{Oids.IfInMulticastPkts}.{i}", () => SnmpValue.C64(Octets(p, p.InBps) / 40_000));
        if (p.Physical && p.IfType == 6)
        {
            Set($"{Oids.Dot3StatsFcsErrors}.{i}", () => SnmpValue.C32(Crc(p)));
            Set($"{Oids.Dot3StatsDuplexStatus}.{i}", () => SnmpValue.Int(p.OperUp(Net) ? 3 : 1));
        }
    }

    long Speed(SimPort p) => p.Speed;

    ulong LastChange(SimPort p)
    {
        var s = Net.Seconds;
        if (p.Flapping) return (ulong)(Math.Floor(s / 75) * 75 * 100);
        if (!p.OperUp(Net)) return (ulong)(Math.Max(0, s - p.DownFor.TotalSeconds) * 100);
        return 30_000;
    }

    ulong Octets(SimPort p, double bps)
    {
        if (!p.EverUp) return 0;
        var s = Net.Seconds;
        var activeSeconds = p.OperUp(Net) ? s : Math.Max(0, s - p.DownFor.TotalSeconds);
        // Rate = bps·(1 + 0.08·sin(t/900 + i)); the counter is its integral, so polled rates wobble ±8% around the configured value.
        var bytesPerSecond = bps / 8;
        var integral = bytesPerSecond * activeSeconds + bytesPerSecond * 0.08 * 900 * (1 - Math.Cos(activeSeconds / 900.0 + p.IfIndex));
        return (ulong)Math.Max(0, integral);
    }

    ulong Crc(SimPort p) => p.CrcPerSecond > 0 ? (ulong)(Net.Seconds * p.CrcPerSecond) : (ulong)(p.EverUp ? p.IfIndex % 3 : 0);

    static byte[] MacBytes(string mac, int offset)
    {
        var b = mac.Split(':').Select(h => Convert.ToByte(h, 16)).ToArray();
        b[5] = (byte)(b[5] + offset);
        return b;
    }

    void BuildEntity()
    {
        Set($"{Oids.EntPhysicalClass}.1", SnmpValue.Int(3));
        Set($"{Oids.EntPhysicalDescr}.1", SnmpValue.Str(_d.Model + " chassis"));
        Set($"{Oids.EntPhysicalName}.1", SnmpValue.Str("Chassis"));
        Set($"{Oids.EntPhysicalModelName}.1", SnmpValue.Str(_d.Model));
        Set($"{Oids.EntPhysicalSerialNum}.1", SnmpValue.Str(_d.Serial));
        Set($"{Oids.EntPhysicalHardwareRev}.1", SnmpValue.Str("A"));
        Set($"{Oids.EntPhysicalSoftwareRev}.1", SnmpValue.Str(_d.Vendor == Vendor.Netgear ? "12.0.17.10" : ""));
        Set($"{Oids.EntPhysicalClass}.2", SnmpValue.Int(6)); Set($"{Oids.EntPhysicalName}.2", SnmpValue.Str("PSU 1"));
        Set($"{Oids.EntPhysicalClass}.3", SnmpValue.Int(7)); Set($"{Oids.EntPhysicalName}.3", SnmpValue.Str("Fan tray 1"));
        if (_d.Temp is { } t && _d.Vendor != Vendor.Cisco)
        {
            Set($"{Oids.EntPhysicalClass}.10", SnmpValue.Int(8));
            Set($"{Oids.EntPhySensorType}.10", SnmpValue.Int(8));
            Set($"{Oids.EntPhySensorScale}.10", SnmpValue.Int(9));
            Set($"{Oids.EntPhySensorPrecision}.10", SnmpValue.Int(0));
            Set($"{Oids.EntPhySensorValue}.10", () => SnmpValue.Int((long)Math.Round(t + Math.Sin(Net.Seconds / 1800))));
            Set($"{Oids.EntPhySensorOperStatus}.10", SnmpValue.Int(1));
        }
    }

    void BuildBridge()
    {
        var phys = _d.Ports.Where(p => p.Physical).ToList();
        foreach (var p in phys)
        {
            Set($"{Oids.Dot1dBasePortIfIndex}.{p.IfIndex}", SnmpValue.Int(p.IfIndex));
            Set($"{Oids.Dot1dStpPortState}.{p.IfIndex}", () => SnmpValue.Int(p.OperUp(Net) ? p.Stp : 1));
        }
        if (_d.Vendor == Vendor.Cisco)
        {
            // CISCO-VTP-MIB / CISCO-VLAN-MEMBERSHIP-MIB (Catalyst does not implement Q-BRIDGE-MIB).
            foreach (var (id, name) in _d.Vlans) Set($"1.3.6.1.4.1.9.9.46.1.3.1.1.4.1.{id}", SnmpValue.Str(name));
            foreach (var p in phys)
            {
                if (p.Mode == SwitchportMode.Trunk)
                {
                    Set($"1.3.6.1.4.1.9.9.46.1.6.1.1.14.{p.IfIndex}", SnmpValue.Int(1));
                    Set($"1.3.6.1.4.1.9.9.46.1.6.1.1.5.{p.IfIndex}", SnmpValue.Int(p.Native));
                    var bits = new byte[128];
                    foreach (var v in p.Allowed.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Append(p.Native)) bits[v / 8] |= (byte)(0x80 >> (v % 8));
                    Set($"1.3.6.1.4.1.9.9.46.1.6.1.1.4.{p.IfIndex}", SnmpValue.Raw(bits));
                }
                else
                {
                    Set($"1.3.6.1.4.1.9.9.46.1.6.1.1.14.{p.IfIndex}", SnmpValue.Int(2));
                    Set($"1.3.6.1.4.1.9.9.68.1.2.2.1.2.{p.IfIndex}", SnmpValue.Int(p.Access));
                }
            }
        }
        if (!_d.BridgeMibOverSnmp) return; // Catalyst IOS: per-VLAN community indexing not modelled; adapters fall back to the CLI.

        foreach (var (id, name) in _d.Vlans)
        {
            Set($"{Oids.Dot1qVlanStaticName}.{id}", SnmpValue.Str(name));
            Set($"{Oids.Dot1qVlanFdbId}.0.{id}", SnmpValue.Gauge((ulong)id));
            var egress = new byte[(phys.Max(p => p.IfIndex) + 7) / 8];
            var untagged = new byte[egress.Length];
            foreach (var p in phys)
            {
                var member = p.Mode == SwitchportMode.Access ? p.Access == id : p.Allowed.Split(',').Contains(id.ToString(CultureInfo.InvariantCulture)) || p.Native == id;
                if (!member) continue;
                egress[(p.IfIndex - 1) / 8] |= (byte)(0x80 >> ((p.IfIndex - 1) % 8));
                if (p.Mode == SwitchportMode.Access || p.Native == id) untagged[(p.IfIndex - 1) / 8] |= (byte)(0x80 >> ((p.IfIndex - 1) % 8));
            }
            Set($"{Oids.Dot1qVlanStaticEgressPorts}.{id}", SnmpValue.Raw(egress));
            Set($"{Oids.Dot1qVlanStaticUntaggedPorts}.{id}", SnmpValue.Raw(untagged));
        }
        foreach (var p in phys) Set($"{Oids.Dot1qPvid}.{p.IfIndex}", SnmpValue.Gauge((ulong)(p.Mode == SwitchportMode.Trunk ? p.Native : p.Access)));

        foreach (var (mac, vlan, port) in Fdb())
        {
            var key = $"{vlan}.{MacAddress.ToOidSuffix(mac)}";
            Set($"{Oids.Dot1qTpFdbPort}.{key}", SnmpValue.Int(port.IfIndex));
            Set($"{Oids.Dot1qTpFdbStatus}.{key}", SnmpValue.Int(3));
        }
    }

    /// <summary>Learned MAC addresses: local endpoints on edge ports, all remote endpoints on the uplink toward the core.</summary>
    internal IEnumerable<(string Mac, int Vlan, SimPort Port)> Fdb() => SimFdb.For(_d);

    void BuildLldp()
    {
        foreach (var p in _d.Ports.Where(p => p.Physical))
        {
            var i = p.IfIndex.ToString(CultureInfo.InvariantCulture);
            Set($"{Oids.LldpLocPortId}.{i}", SnmpValue.Str(p.Name));
            Set($"{Oids.LldpLocPortDesc}.{i}", SnmpValue.Str(p.Name));
            if (!p.OperUp(Net)) continue;
            string? name = null, port = null, desc = null; byte caps = 0;
            if (p.Neighbor is { } nb) { name = nb.Device.Hostname; port = nb.Port.Name; desc = nb.Device.SysDescr.Split('\r', '\n')[0]; caps = (byte)(0x20 | (nb.Device.Hostname.StartsWith("CORE") || nb.Device.Hostname.StartsWith("DIST") ? 0x08 : 0)); }
            else if (p.Macs.FirstOrDefault() is { Kind: "AP" or "Phone" } ep) { name = ep.Kind == "AP" ? $"AP-{ep.Mac[^5..].Replace(":", "")}" : $"SEP{ep.Mac.Replace(":", "").ToUpperInvariant()}"; port = "eth0"; desc = ep.Kind == "AP" ? "Wireless access point" : "IP phone"; caps = (byte)(ep.Kind == "AP" ? 0x10 : 0x04); }
            else if (p.LldpPlatform.Length > 0) { name = "WS-ACC-22"; port = p.Macs.FirstOrDefault().Mac ?? "eth0"; desc = p.LldpPlatform; caps = 0x01; }
            if (name == null) continue;
            var k = $"0.{i}.1";
            Set($"{Oids.LldpRemChassisId}.{k}", SnmpValue.Raw(MacBytes(p.Neighbor?.Device.Mac ?? "02:00:00:00:00:00", 0)));
            Set($"{Oids.LldpRemPortId}.{k}", SnmpValue.Str(port!));
            Set($"{Oids.LldpRemPortDesc}.{k}", SnmpValue.Str(port!));
            Set($"{Oids.LldpRemSysName}.{k}", SnmpValue.Str(name));
            Set($"{Oids.LldpRemSysDesc}.{k}", SnmpValue.Str(desc!));
            Set($"{Oids.LldpRemSysCapEnabled}.{k}", SnmpValue.Raw(new[] { caps, (byte)0 }));
            if (_d.Vendor == Vendor.Cisco && p.Neighbor is { } cn && cn.Device.Vendor == Vendor.Cisco)
            {
                var ck = $"{i}.1";
                Set($"1.3.6.1.4.1.9.9.23.1.2.1.1.6.{ck}", SnmpValue.Str(cn.Device.Hostname));
                Set($"1.3.6.1.4.1.9.9.23.1.2.1.1.7.{ck}", SnmpValue.Str(cn.Port.Name));
                Set($"1.3.6.1.4.1.9.9.23.1.2.1.1.8.{ck}", SnmpValue.Str("cisco " + cn.Device.Model));
                Set($"1.3.6.1.4.1.9.9.23.1.2.1.1.4.{ck}", SnmpValue.Raw(cn.Device.Ip.Split('.').Select(byte.Parse).ToArray()));
            }
        }
    }

    void BuildArp()
    {
        if (!(_d.Hostname.StartsWith("CORE") || _d.Hostname.StartsWith("DIST"))) return;
        var svi = _d.Ports.FirstOrDefault(p => !p.Physical && p.IfType is 53 or 136)?.IfIndex ?? 1;
        foreach (var dev in Net.Devices)
            foreach (var p in dev.Ports)
                foreach (var m in p.Macs.Where(m => m.Ip.Length > 0))
                    Set($"{Oids.IpNetToMediaPhysAddress}.{svi}.{m.Ip}", SnmpValue.Raw(m.Mac.Split(':').Select(h => Convert.ToByte(h, 16)).ToArray()));
    }

    void BuildPoe()
    {
        if (_d.PoeBudget <= 0) return;
        foreach (var p in _d.Ports.Where(p => p.Poe))
        {
            var n = p.Name.Split('/').Last();
            var k = $"1.{n}";
            Set($"{Oids.PethPsePortAdminEnable}.{k}", SnmpValue.Int(1));
            Set($"{Oids.PethPsePortDetectionStatus}.{k}", () => SnmpValue.Int(p.PoeState == 3 && !p.OperUp(Net) ? 2 : p.PoeState));
            Set($"{Oids.PethPsePortPowerClassifications}.{k}", SnmpValue.Int(p.PoeState == 3 ? (p.PoeW > 7 ? 5 : 3) : 1));
        }
        Set($"{Oids.PethMainPsePower}.1", SnmpValue.Gauge((ulong)_d.PoeBudget));
        Set($"{Oids.PethMainPseOperStatus}.1", SnmpValue.Int(1));
        Set($"{Oids.PethMainPseConsumptionPower}.1", () => SnmpValue.Gauge((ulong)_d.PoeUsed));
    }

    void BuildVendorHealth()
    {
        double Jitter(double v, double amp = 3) => Math.Clamp(v + amp * Math.Sin(Net.Seconds / 300 + v), 0, 100);
        switch (_d.Vendor)
        {
            case Vendor.Cisco:
                if (_d.Cpu is { } c) Set("1.3.6.1.4.1.9.9.109.1.1.1.1.8.1", () => SnmpValue.Gauge((ulong)Jitter(c)));
                if (_d.Mem is { } m) { Set("1.3.6.1.4.1.9.9.48.1.1.1.5.1", () => SnmpValue.Gauge((ulong)(m * 4_000_000))); Set("1.3.6.1.4.1.9.9.48.1.1.1.6.1", () => SnmpValue.Gauge((ulong)((100 - m) * 4_000_000))); }
                if (_d.Temp is { } t) Set("1.3.6.1.4.1.9.9.13.1.3.1.3.1", () => SnmpValue.Gauge((ulong)Math.Round(t + Math.Sin(Net.Seconds / 1800))));
                if (_d.Fan is { } f) Set("1.3.6.1.4.1.9.9.13.1.4.1.3.1", SnmpValue.Int(f));
                if (_d.Psu is { } s) Set("1.3.6.1.4.1.9.9.13.1.5.1.3.1", SnmpValue.Int(s));
                break;
            case Vendor.Huawei:
                Set($"{Oids.EntPhysicalClass}.9", SnmpValue.Int(9)); Set($"{Oids.EntPhysicalModelName}.9", SnmpValue.Str(_d.Model + " main board"));
                if (_d.Cpu is { } hc) Set("1.3.6.1.4.1.2011.5.25.31.1.1.1.1.5.9", () => SnmpValue.Int((long)Jitter(hc)));
                if (_d.Mem is { } hm) Set("1.3.6.1.4.1.2011.5.25.31.1.1.1.1.7.9", () => SnmpValue.Int((long)Jitter(hm, 1)));
                if (_d.Temp is { } ht) Set("1.3.6.1.4.1.2011.5.25.31.1.1.1.1.11.9", () => SnmpValue.Int((long)ht));
                Set("1.3.6.1.4.1.2011.5.25.31.1.1.1.1.5.1", SnmpValue.Int(0));
                break;
            case Vendor.Aruba when _d.SysObjectId.StartsWith("1.3.6.1.4.1.11."):
                if (_d.Cpu is { } ac) Set("1.3.6.1.4.1.11.2.14.11.5.1.9.6.1.0", () => SnmpValue.Int((long)Jitter(ac, 1)));
                break;
        }
    }
}

internal static class SimFdb
{
    public static IEnumerable<(string Mac, int Vlan, SimPort Port)> For(SimDevice d)
    {
        var net = d.Net;
        foreach (var p in d.Ports.Where(p => p.Physical && p.OperUp(net)))
            foreach (var m in p.Macs) yield return (m.Mac, m.Vlan, p);
        // Everything not local is learned on the uplink toward the core (first uplink that is up).
        var uplink = d.Ports.FirstOrDefault(p => p.Uplink && p.OperUp(net) && p.Neighbor is { } nb && (nb.Device.Hostname.StartsWith("CORE") || nb.Device.Hostname.StartsWith("DIST")))
                     ?? d.Ports.FirstOrDefault(p => p.Uplink && p.OperUp(net));
        if (uplink == null) yield break;
        foreach (var other in net.Devices.Where(o => o != d && !o.Offline))
            foreach (var p in other.Ports.Where(p => p.Physical && p.OperUp(net) && !p.Uplink))
                foreach (var m in p.Macs)
                {
                    // On core/distribution, a MAC is learned on the downlink toward its access switch.
                    var down = d.Ports.FirstOrDefault(x => x.Neighbor is { } n && n.Device == other && x.OperUp(net) && n.Port.OperUp(net) && x.Stp == 5 && n.Port.Stp == 5);
                    yield return (m.Mac, m.Vlan, down ?? uplink);
                }
    }
}
