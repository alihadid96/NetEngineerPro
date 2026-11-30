using System.Globalization;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;

namespace NetEngineerPro.Core.Vendors;

/// <summary>
/// Shared collection logic based only on standard MIBs (IF-MIB, EtherLike-MIB, ENTITY-MIB, ENTITY-SENSOR-MIB,
/// BRIDGE-MIB, Q-BRIDGE-MIB, LLDP-MIB, IP-MIB, POWER-ETHERNET-MIB). Vendor adapters override identity parsing,
/// health OIDs, CLI command syntax and cable-test parsing. This is also the "standard SNMP fallback" the spec requires.
/// </summary>
public abstract class VendorAdapterBase : IVendorAdapter
{
    public abstract Vendor Vendor { get; }
    public abstract string Name { get; }
    public abstract VendorMatch? Detect(string sysObjectId, string sysDescr);
    public abstract IEnumerable<CompatibilityEntry> Compatibility { get; }

    // ---------------------------------------------------------------- collection

    public virtual async Task<DeviceSnapshot> CollectAsync(AdapterContext ctx, CollectionScope scope, CancellationToken ct = default)
    {
        var s = new DeviceSnapshot { CollectedUtc = ctx.UtcNow() };
        var snmp = ctx.Snmp;

        var sys = await snmp.GetManyAsync(new[] { Oids.SysDescr, Oids.SysObjectId, Oids.SysUpTime, Oids.SysName, Oids.SysLocation, Oids.SysContact }, ct).ConfigureAwait(false);
        string V(string oid) => sys.FirstOrDefault(v => v.Oid == oid)?.Value is { Exists: true } x ? x.AsString().Trim() : "";
        s.SysDescr = V(Oids.SysDescr);
        s.SysObjectId = V(Oids.SysObjectId).TrimStart('.');
        s.SysName = V(Oids.SysName);
        s.SysLocation = V(Oids.SysLocation);
        s.SysContact = V(Oids.SysContact);
        var up = sys.FirstOrDefault(v => v.Oid == Oids.SysUpTime)?.Value.AsULong();
        if (up != null) s.UptimeSeconds = (long)(up.Value / 100);
        s.ObservedCapabilities.Add(Capability.InterfaceMonitoring);
        s.Family = Detect(s.SysObjectId, s.SysDescr)?.Family ?? "";

        if (scope.HasFlag(CollectionScope.Identity) && scope != CollectionScope.Availability)
            await CollectEntityAsync(ctx, s, ct).ConfigureAwait(false);
        ParseIdentity(s);

        Dictionary<int, int> bridgePortToIf = new();
        if (scope.HasFlag(CollectionScope.Interfaces))
        {
            await CollectInterfacesAsync(ctx, s, ct).ConfigureAwait(false);
            bridgePortToIf = await BridgePortMapAsync(snmp, ct).ConfigureAwait(false);
            await CollectStpAsync(snmp, s, bridgePortToIf, ct).ConfigureAwait(false);
        }
        if (scope.HasFlag(CollectionScope.Vlans) && s.Ports.Count > 0) await CollectVlansAsync(snmp, s, bridgePortToIf, ct).ConfigureAwait(false);
        if (scope.HasFlag(CollectionScope.Neighbors) && s.Ports.Count > 0) await CollectNeighborsAsync(ctx, s, ct).ConfigureAwait(false);
        if (scope.HasFlag(CollectionScope.MacTable) && s.Ports.Count > 0)
        {
            await CollectMacTableAsync(snmp, s, bridgePortToIf, ct).ConfigureAwait(false);
            if (s.Macs.Count == 0) await MacTableCliFallbackAsync(ctx, s, ct).ConfigureAwait(false);
        }
        if (scope.HasFlag(CollectionScope.Arp)) await CollectArpAsync(snmp, s, ct).ConfigureAwait(false);
        if (scope.HasFlag(CollectionScope.Poe) && s.Ports.Count > 0) await CollectPoeAsync(snmp, s, ct).ConfigureAwait(false);
        if (scope.HasFlag(CollectionScope.Health)) await CollectHealthAsync(ctx, s, ct).ConfigureAwait(false);
        if (s.Ports.Count > 0) { ApplyModelUplinkSlots(s); DetectUplinks(s); }
        return s;
    }

    static readonly Regex ModelSfp = new(@"(\d+)\s*-?SFP(\+|28|56)?(?![\w])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Model names such as "2930F-48G-PoE+-4SFP+" or "6300M 48SR5 CL6 PoE 4SFP56" state how many SFP cages the chassis has.
    /// The highest-numbered physical ports whose names carry no media hint are marked as those cages.
    /// </summary>
    protected virtual void ApplyModelUplinkSlots(DeviceSnapshot s)
    {
        var m = ModelSfp.Match(s.Model + " " + FirstLine(s.SysDescr));
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var n) || n <= 0 || n > 8) return;
        var media = m.Groups[2].Value switch { "+" => PortMediaType.SfpPlus, "28" or "56" => PortMediaType.Sfp28, _ => PortMediaType.Sfp };
        foreach (var unit in s.Ports.Where(p => p.IsPhysical && p.MediaType != PortMediaType.Management).GroupBy(p => p.Unit))
        {
            var candidates = unit.OrderBy(p => p.PortNumber).ToList();
            if (candidates.Count <= n) continue;
            foreach (var p in candidates.TakeLast(n).Where(p => p.MediaType == PortMediaType.Rj45)) p.MediaType = media;
        }
    }

    /// <summary>Extract model/OS/firmware from sysDescr when ENTITY-MIB did not provide them.</summary>
    protected virtual void ParseIdentity(DeviceSnapshot s) { }

    protected virtual async Task CollectEntityAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        var snmp = ctx.Snmp;
        var cls = await snmp.TryColumnAsync(Oids.EntPhysicalClass, ct).ConfigureAwait(false);
        if (cls.Count == 0) { s.Limitations.Add("ENTITY-MIB not available: model and serial number are taken from sysDescr where possible."); return; }
        var model = await snmp.TryColumnAsync(Oids.EntPhysicalModelName, ct).ConfigureAwait(false);
        var serial = await snmp.TryColumnAsync(Oids.EntPhysicalSerialNum, ct).ConfigureAwait(false);
        var sw = await snmp.TryColumnAsync(Oids.EntPhysicalSoftwareRev, ct).ConfigureAwait(false);
        var hw = await snmp.TryColumnAsync(Oids.EntPhysicalHardwareRev, ct).ConfigureAwait(false);
        var name = await snmp.TryColumnAsync(Oids.EntPhysicalName, ct).ConfigureAwait(false);
        var descr = await snmp.TryColumnAsync(Oids.EntPhysicalDescr, ct).ConfigureAwait(false);
        string Get(Dictionary<string, SnmpValue> d, string k) => d.TryGetValue(k, out var v) ? v.AsString().Trim() : "";

        var chassis = cls.Where(kv => kv.Value.AsLong() == 3).Select(kv => kv.Key).OrderBy(k => int.TryParse(k, out var i) ? i : int.MaxValue).ToList();
        var first = chassis.FirstOrDefault(k => Get(model, k) != "" || Get(serial, k) != "") ?? chassis.FirstOrDefault();
        if (first != null)
        {
            if (Get(model, first) != "") s.Model = Get(model, first);
            if (Get(serial, first) != "") s.SerialNumber = Get(serial, first);
            if (Get(sw, first) != "") s.FirmwareVersion = Get(sw, first);
            if (Get(hw, first) != "") s.HardwareRevision = Get(hw, first);
        }
        if (string.IsNullOrEmpty(s.SerialNumber))
            s.SerialNumber = cls.Where(kv => kv.Value.AsLong() is 3 or 9).Select(kv => Get(serial, kv.Key)).FirstOrDefault(x => x != "") ?? "";
        s.StackMembers = Math.Max(1, chassis.Count(k => Get(model, k) != "" || Get(serial, k) != ""));
        foreach (var kv in cls.Where(kv => kv.Value.AsLong() == 9))
        {
            var label = Get(model, kv.Key);
            if (label == "") label = Get(descr, kv.Key);
            if (label == "") label = Get(name, kv.Key);
            if (label != "" && s.Modules.Count < 64) s.Modules.Add(label);
        }
    }

    protected virtual async Task CollectInterfacesAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        var t = ctx.Snmp;
        var descr = await t.ColumnAsync(Oids.IfDescr, ct).ConfigureAwait(false);
        if (descr.Count == 0) { s.Limitations.Add("IF-MIB ifTable returned no rows."); return; }
        var type = await t.TryColumnAsync(Oids.IfType, ct).ConfigureAwait(false);
        var mtu = await t.TryColumnAsync(Oids.IfMtu, ct).ConfigureAwait(false);
        var speed = await t.TryColumnAsync(Oids.IfSpeed, ct).ConfigureAwait(false);
        var phys = await t.TryColumnAsync(Oids.IfPhysAddress, ct).ConfigureAwait(false);
        var admin = await t.TryColumnAsync(Oids.IfAdminStatus, ct).ConfigureAwait(false);
        var oper = await t.TryColumnAsync(Oids.IfOperStatus, ct).ConfigureAwait(false);
        var lastChange = await t.TryColumnAsync(Oids.IfLastChange, ct).ConfigureAwait(false);
        var inErr = await t.TryColumnAsync(Oids.IfInErrors, ct).ConfigureAwait(false);
        var outErr = await t.TryColumnAsync(Oids.IfOutErrors, ct).ConfigureAwait(false);
        var inDisc = await t.TryColumnAsync(Oids.IfInDiscards, ct).ConfigureAwait(false);
        var outDisc = await t.TryColumnAsync(Oids.IfOutDiscards, ct).ConfigureAwait(false);
        var ifName = await t.TryColumnAsync(Oids.IfName, ct).ConfigureAwait(false);
        var alias = await t.TryColumnAsync(Oids.IfAlias, ct).ConfigureAwait(false);
        var high = await t.TryColumnAsync(Oids.IfHighSpeed, ct).ConfigureAwait(false);
        var hcIn = await t.TryColumnAsync(Oids.IfHCInOctets, ct).ConfigureAwait(false);
        var hcOut = await t.TryColumnAsync(Oids.IfHCOutOctets, ct).ConfigureAwait(false);
        var hcInU = await t.TryColumnAsync(Oids.IfHCInUcastPkts, ct).ConfigureAwait(false);
        Dictionary<string, SnmpValue> inOct = new(), outOct = new(), inU = new();
        if (hcIn.Count == 0) inOct = await t.TryColumnAsync(Oids.IfInOctets, ct).ConfigureAwait(false);
        if (hcOut.Count == 0) outOct = await t.TryColumnAsync(Oids.IfOutOctets, ct).ConfigureAwait(false);
        if (hcInU.Count == 0) inU = await t.TryColumnAsync(Oids.IfInUcastPkts, ct).ConfigureAwait(false);
        var bc = await t.TryColumnAsync(Oids.IfInBroadcastPkts, ct).ConfigureAwait(false);
        var mc = await t.TryColumnAsync(Oids.IfInMulticastPkts, ct).ConfigureAwait(false);
        var fcs = await t.TryColumnAsync(Oids.Dot3StatsFcsErrors, ct).ConfigureAwait(false);
        var duplex = await t.TryColumnAsync(Oids.Dot3StatsDuplexStatus, ct).ConfigureAwait(false);
        if (fcs.Count == 0) s.Limitations.Add("EtherLike-MIB dot3StatsFCSErrors not available: CRC/FCS errors are reported as Not Available (ifInErrors is still monitored).");

        foreach (var (idx, d) in descr)
        {
            if (!int.TryParse(idx, out var ifIndex)) continue;
            var p = new Port { IfIndex = ifIndex };
            p.Description = d.AsString().Trim();
            p.Name = ifName.TryGetValue(idx, out var n) && n.AsString().Trim() != "" ? n.AsString().Trim() : p.Description;
            p.Alias = alias.TryGetValue(idx, out var a) ? a.AsString().Trim() : "";
            p.IfType = (int)(type.TryGetValue(idx, out var ty) ? ty.AsLong() ?? 0 : 0);
            p.Mtu = mtu.TryGetValue(idx, out var m) ? (int?)m.AsLong() : null;
            p.PhysAddress = phys.TryGetValue(idx, out var pa) ? pa.AsMac() : "";
            p.AdminStatus = admin.TryGetValue(idx, out var ad) ? (AdminStatus)(ad.AsLong() ?? 0) : AdminStatus.Unknown;
            p.OperStatus = oper.TryGetValue(idx, out var op) ? (OperStatus)(op.AsLong() ?? 0) : OperStatus.Unknown;
            p.LastChangeTicks = lastChange.TryGetValue(idx, out var lc) ? lc.AsLong() : null;
            long? spd = high.TryGetValue(idx, out var hs) && hs.AsLong() is > 0 and var h ? h : speed.TryGetValue(idx, out var sp) && sp.AsLong() is > 0 and var ls ? ls / 1_000_000 : null;
            if (p.OperStatus == OperStatus.Up) p.SpeedMbps = spd;
            p.MaxSpeedMbps = spd;
            p.InOctets = hcIn.TryGetValue(idx, out var hi) ? hi.AsULong() : inOct.TryGetValue(idx, out var io) ? io.AsULong() : null;
            p.OutOctets = hcOut.TryGetValue(idx, out var ho) ? ho.AsULong() : outOct.TryGetValue(idx, out var oo) ? oo.AsULong() : null;
            p.InUcastPkts = hcInU.TryGetValue(idx, out var hu) ? hu.AsULong() : inU.TryGetValue(idx, out var iu) ? iu.AsULong() : null;
            p.InErrors = inErr.TryGetValue(idx, out var ie) ? ie.AsULong() : null;
            p.OutErrors = outErr.TryGetValue(idx, out var oe) ? oe.AsULong() : null;
            p.InDiscards = inDisc.TryGetValue(idx, out var id) ? id.AsULong() : null;
            p.OutDiscards = outDisc.TryGetValue(idx, out var od) ? od.AsULong() : null;
            p.InBroadcast = bc.TryGetValue(idx, out var b) ? b.AsULong() : null;
            p.InMulticast = mc.TryGetValue(idx, out var mm) ? mm.AsULong() : null;
            p.CrcErrors = fcs.TryGetValue(idx, out var f) ? f.AsULong() : null;
            p.Duplex = duplex.TryGetValue(idx, out var du) ? du.AsLong() switch { 2 => DuplexMode.Half, 3 => DuplexMode.Full, _ => DuplexMode.Unknown } : DuplexMode.Unknown;
            p.LastPolledUtc = s.CollectedUtc;
            ClassifyPort(p);
            s.Ports.Add(p);
        }
        foreach (var p in s.Ports.Where(p => p.IfType == Oids.IfTypeLag)) p.LagName = p.Name;
        if (string.IsNullOrEmpty(s.ManagementMac))
            s.ManagementMac = s.Ports.Where(p => !p.IsPhysical && p.PhysAddress.Length == 17 && p.PhysAddress != "00:00:00:00:00:00").Select(p => p.PhysAddress).FirstOrDefault() ?? "";
    }

    static readonly Regex Digits = new(@"\d+", RegexOptions.Compiled);

    /// <summary>Decides physical vs logical, stack unit, front-panel number and media type from ifType/ifName.</summary>
    protected virtual void ClassifyPort(Port p)
    {
        var name = p.Name;
        var lower = name.ToLowerInvariant();
        p.IsPhysical = Oids.PhysicalEthernetTypes.Contains(p.IfType)
                       && !lower.StartsWith("vlan") && !lower.StartsWith("null") && !lower.Contains("loopback")
                       && !lower.StartsWith("port-channel") && !lower.StartsWith("eth-trunk") && !lower.StartsWith("po") && !lower.StartsWith("lag") && !lower.StartsWith("bagg") && !lower.StartsWith("ch");
        var nums = Digits.Matches(name).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
        if (nums.Count >= 1) p.PortNumber = nums[^1];
        p.Unit = nums.Count >= 3 ? Math.Max(1, nums[0]) : 1;
        p.MediaType = GuessMedia(p);
        if (IsManagementPort(p)) p.MediaType = PortMediaType.Management;
    }

    protected virtual bool IsManagementPort(Port p)
    {
        var l = p.Name.ToLowerInvariant();
        return l.StartsWith("meth") || l.StartsWith("mgmt") || l.Contains("management") || l == "oobm" || l.StartsWith("fastethernet0") && !l.Contains('/');
    }

    protected virtual PortMediaType GuessMedia(Port p)
    {
        var l = p.Name.ToLowerInvariant();
        if (l.StartsWith("hundredgig") || l.StartsWith("100ge") || l.StartsWith("hu")) return PortMediaType.Qsfp28;
        if (l.StartsWith("fortygig") || l.StartsWith("40ge") || l.StartsWith("fo")) return PortMediaType.Qsfp;
        if (l.StartsWith("twentyfivegig") || l.StartsWith("25ge") || l.StartsWith("twe")) return PortMediaType.Sfp28;
        if (l.StartsWith("tengig") || l.StartsWith("xgigabit") || l.StartsWith("10ge") || l.StartsWith("te")) return PortMediaType.SfpPlus;
        if (p.MaxSpeedMbps >= 100_000) return PortMediaType.Qsfp28;
        if (p.MaxSpeedMbps >= 40_000) return PortMediaType.Qsfp;
        if (p.MaxSpeedMbps >= 25_000) return PortMediaType.Sfp28;
        return PortMediaType.Rj45;
    }

    static async Task<Dictionary<int, int>> BridgePortMapAsync(ISnmpTransport t, CancellationToken ct)
    {
        var map = new Dictionary<int, int>();
        foreach (var (k, v) in await t.TryColumnAsync(Oids.Dot1dBasePortIfIndex, ct).ConfigureAwait(false))
            if (int.TryParse(k, out var bp) && v.AsLong() is { } ifi) map[bp] = (int)ifi;
        return map;
    }

    protected virtual async Task CollectStpAsync(ISnmpTransport t, DeviceSnapshot s, Dictionary<int, int> bp2if, CancellationToken ct)
    {
        var st = await t.TryColumnAsync(Oids.Dot1dStpPortState, ct).ConfigureAwait(false);
        foreach (var (k, v) in st)
        {
            if (!int.TryParse(k, out var bp) || !bp2if.TryGetValue(bp, out var ifi)) continue;
            var port = s.Ports.FirstOrDefault(p => p.IfIndex == ifi);
            if (port == null) continue;
            port.StpState = v.AsLong() switch { 1 => "Disabled", 2 => "Blocking", 3 => "Listening", 4 => "Learning", 5 => "Forwarding", 6 => "Broken", _ => "" };
        }
    }

    protected virtual async Task CollectVlansAsync(ISnmpTransport t, DeviceSnapshot s, Dictionary<int, int> bp2if, CancellationToken ct)
    {
        var names = await t.TryColumnAsync(Oids.Dot1qVlanStaticName, ct).ConfigureAwait(false);
        foreach (var (k, v) in names)
            if (int.TryParse(k, out var vid)) s.Vlans.Add(new Vlan { VlanId = vid, Name = v.AsString().Trim() });
        if (s.Vlans.Count > 0) s.ObservedCapabilities.Add(Capability.VlanMonitoring);
        else s.Limitations.Add("Q-BRIDGE-MIB VLAN table not available over SNMP.");

        var pvid = await t.TryColumnAsync(Oids.Dot1qPvid, ct).ConfigureAwait(false);
        foreach (var (k, v) in pvid)
        {
            if (!int.TryParse(k, out var bp)) continue;
            var ifi = bp2if.TryGetValue(bp, out var x) ? x : bp;
            var port = s.Ports.FirstOrDefault(p => p.IfIndex == ifi);
            if (port != null && v.AsLong() is { } vid) { port.AccessVlan = (int)vid; port.NativeVlan = (int)vid; }
        }

        // Egress/untagged bitmaps: a port that egresses tagged in any VLAN is a trunk.
        var egress = await t.TryColumnAsync(Oids.Dot1qVlanStaticEgressPorts, ct).ConfigureAwait(false);
        var untagged = await t.TryColumnAsync(Oids.Dot1qVlanStaticUntaggedPorts, ct).ConfigureAwait(false);
        if (egress.Count == 0) return;
        var tagged = new Dictionary<int, List<int>>();
        foreach (var (k, v) in egress)
        {
            if (!int.TryParse(k, out var vid) || v.Bytes == null) continue;
            var eg = PortBitmap(v.Bytes);
            var un = untagged.TryGetValue(k, out var u) && u.Bytes != null ? PortBitmap(u.Bytes).ToHashSet() : new HashSet<int>();
            foreach (var bp in eg.Where(bp => !un.Contains(bp)))
            {
                var ifi = bp2if.TryGetValue(bp, out var x) ? x : bp;
                if (!tagged.TryGetValue(ifi, out var list)) tagged[ifi] = list = new();
                list.Add(vid);
            }
        }
        foreach (var p in s.Ports.Where(p => p.IsPhysical || p.IfType == Oids.IfTypeLag))
        {
            if (tagged.TryGetValue(p.IfIndex, out var vids) && vids.Count > 0)
            {
                p.Mode = SwitchportMode.Trunk;
                p.AllowedVlans = VlanList.Compress(vids.Append(p.NativeVlan ?? 0).Where(v => v > 0));
                p.AccessVlan = null;
            }
            else if (p.AccessVlan != null) p.Mode = SwitchportMode.Access;
        }
    }

    /// <summary>Q-BRIDGE PortList: bit 7 of the first octet is bridge port 1.</summary>
    public static IEnumerable<int> PortBitmap(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
            for (var bit = 0; bit < 8; bit++)
                if ((bytes[i] & (0x80 >> bit)) != 0) yield return i * 8 + bit + 1;
    }

    protected virtual async Task CollectNeighborsAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        var t = ctx.Snmp;
        var sysName = await t.TryColumnAsync(Oids.LldpRemSysName, ct).ConfigureAwait(false);
        var portId = await t.TryColumnAsync(Oids.LldpRemPortId, ct).ConfigureAwait(false);
        if (sysName.Count == 0 && portId.Count == 0) { s.Limitations.Add("LLDP-MIB remote table empty or not available."); return; }
        s.ObservedCapabilities.Add(Capability.Lldp);
        var portDesc = await t.TryColumnAsync(Oids.LldpRemPortDesc, ct).ConfigureAwait(false);
        var chassis = await t.TryColumnAsync(Oids.LldpRemChassisId, ct).ConfigureAwait(false);
        var sysDesc = await t.TryColumnAsync(Oids.LldpRemSysDesc, ct).ConfigureAwait(false);
        var caps = await t.TryColumnAsync(Oids.LldpRemSysCapEnabled, ct).ConfigureAwait(false);
        var locId = await t.TryColumnAsync(Oids.LldpLocPortId, ct).ConfigureAwait(false);
        var locDesc = await t.TryColumnAsync(Oids.LldpLocPortDesc, ct).ConfigureAwait(false);

        foreach (var key in sysName.Keys.Union(portId.Keys))
        {
            var parts = key.Split('.');
            if (parts.Length < 3 || !int.TryParse(parts[1], out var localNum)) continue;
            var port = MapLldpLocalPort(s, localNum, locId.TryGetValue(parts[1], out var li) ? li.AsString() : "", locDesc.TryGetValue(parts[1], out var ld) ? ld.AsString() : "");
            var capBits = caps.TryGetValue(key, out var cb) && cb.Bytes is { Length: > 0 } cbb ? cbb[0] : (byte)0;
            var link = new NeighborLink
            {
                Protocol = NeighborProtocol.Lldp,
                LocalIfIndex = port?.IfIndex ?? 0,
                LocalPort = port?.Name ?? $"LLDP port {localNum}",
                RemoteName = sysName.TryGetValue(key, out var sn) ? sn.AsString().Trim() : "",
                RemotePort = portDesc.TryGetValue(key, out var pd) && pd.AsString().Trim() != "" ? pd.AsString().Trim() : portId.TryGetValue(key, out var pi) ? pi.ToString() : "",
                RemoteChassisId = chassis.TryGetValue(key, out var ch) ? ch.AsMac() : "",
                RemotePlatform = sysDesc.TryGetValue(key, out var sd) ? FirstLine(sd.AsString()) : "",
                RemoteCapabilities = LldpCaps(capBits),
                LastSeenUtc = s.CollectedUtc,
            };
            s.Neighbors.Add(link);
            if (port != null)
            {
                port.NeighborName = link.RemoteName; port.NeighborPort = link.RemotePort; port.NeighborProtocol = "LLDP"; port.NeighborPlatform = link.RemotePlatform;
            }
        }
    }

    /// <summary>
    /// lldpLocPortNum is not guaranteed to equal ifIndex; match by the local port ID/description against ifName/ifDescr first,
    /// then fall back to treating the number as an ifIndex.
    /// </summary>
    protected virtual Port? MapLldpLocalPort(DeviceSnapshot s, int localNum, string locId, string locDesc)
    {
        bool Eq(string a, string b) => a.Length > 0 && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        return s.Ports.FirstOrDefault(p => Eq(locId, p.Name) || Eq(locId, p.Description) || Eq(locDesc, p.Name) || Eq(locDesc, p.Description))
               ?? s.Ports.FirstOrDefault(p => p.IfIndex == localNum && p.IsPhysical);
    }

    static string LldpCaps(byte b)
    {
        var l = new List<string>();
        if ((b & 0x20) != 0) l.Add("Bridge");
        if ((b & 0x08) != 0) l.Add("Router");
        if ((b & 0x10) != 0) l.Add("WLAN AP");
        if ((b & 0x04) != 0) l.Add("Telephone");
        if ((b & 0x01) != 0) l.Add("Station");
        return string.Join(",", l);
    }

    protected static string FirstLine(string s) => s.Split('\n', '\r').FirstOrDefault(x => x.Trim() != "")?.Trim() ?? "";

    protected virtual async Task CollectMacTableAsync(ISnmpTransport t, DeviceSnapshot s, Dictionary<int, int> bp2if, CancellationToken ct)
    {
        var q = await t.TryColumnAsync(Oids.Dot1qTpFdbPort, ct).ConfigureAwait(false);
        var qs = q.Count > 0 ? await t.TryColumnAsync(Oids.Dot1qTpFdbStatus, ct).ConfigureAwait(false) : new();
        var fdbToVlan = new Dictionary<long, int>();
        if (q.Count > 0)
            foreach (var (k, v) in await t.TryColumnAsync(Oids.Dot1qVlanFdbId, ct).ConfigureAwait(false))
            {
                var parts = k.Split('.');
                if (parts.Length == 2 && int.TryParse(parts[1], out var vid) && v.AsLong() is { } fid) fdbToVlan[fid] = vid;
            }
        IEnumerable<(string idx, SnmpValue port, int? vlan, long? status)> rows;
        if (q.Count > 0)
            rows = q.Select(kv =>
            {
                var parts = kv.Key.Split('.');
                int? vlan = long.TryParse(parts[0], out var fid) ? fdbToVlan.TryGetValue(fid, out var mv) ? mv : (int)fid : null;
                return (kv.Key, kv.Value, vlan, qs.TryGetValue(kv.Key, out var st) ? st.AsLong() : null);
            });
        else
        {
            var d = await t.TryColumnAsync(Oids.Dot1dTpFdbPort, ct).ConfigureAwait(false);
            var ds = await t.TryColumnAsync(Oids.Dot1dTpFdbStatus, ct).ConfigureAwait(false);
            if (d.Count == 0) { s.Limitations.Add("MAC address table (BRIDGE-MIB/Q-BRIDGE-MIB) not available over SNMP."); return; }
            rows = d.Select(kv => (kv.Key, kv.Value, (int?)null, ds.TryGetValue(kv.Key, out var st) ? st.AsLong() : null));
        }
        s.ObservedCapabilities.Add(Capability.MacTable);
        foreach (var (idx, portVal, vlan, status) in rows)
        {
            if (status is 4 or 5) continue; // self / mgmt entries
            var bp = (int)(portVal.AsLong() ?? 0);
            if (bp == 0) continue;
            var ifi = bp2if.TryGetValue(bp, out var x) ? x : bp;
            var port = s.Ports.FirstOrDefault(p => p.IfIndex == ifi);
            var mac = MacAddress.FromOidSuffix(idx);
            if (mac == "") continue;
            s.Macs.Add(new MacEntry { Mac = mac, IfIndex = ifi, PortName = port?.Name ?? $"bridge port {bp}", Vlan = vlan, FirstSeenUtc = s.CollectedUtc, LastSeenUtc = s.CollectedUtc });
        }
        foreach (var g in s.Macs.GroupBy(m => m.IfIndex))
        {
            var port = s.Ports.FirstOrDefault(p => p.IfIndex == g.Key);
            if (port != null) port.EndpointCount = g.Select(m => m.Mac).Distinct().Count();
        }
    }

    /// <summary>Vendor hook used when the MAC table is not available over SNMP.</summary>
    protected virtual Task MacTableCliFallbackAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct) => Task.CompletedTask;

    protected virtual async Task CollectArpAsync(ISnmpTransport t, DeviceSnapshot s, CancellationToken ct)
    {
        var arp = await t.TryColumnAsync(Oids.IpNetToMediaPhysAddress, ct).ConfigureAwait(false);
        foreach (var (k, v) in arp)
        {
            var parts = k.Split('.');
            if (parts.Length != 5) continue;
            s.Arp.Add(new ArpEntry { IfIndex = int.TryParse(parts[0], out var i) ? i : 0, IpAddress = string.Join(".", parts[1..]), Mac = v.AsMac(), LastSeenUtc = s.CollectedUtc });
        }
        if (arp.Count > 0) return;
        var arp2 = await t.TryColumnAsync(Oids.IpNetToPhysicalPhysAddress, ct).ConfigureAwait(false);
        foreach (var (k, v) in arp2)
        {
            var parts = k.Split('.');
            // ifIndex.addrType(1=ipv4).len(4).a.b.c.d
            if (parts.Length == 7 && parts[1] == "1")
                s.Arp.Add(new ArpEntry { IfIndex = int.TryParse(parts[0], out var i) ? i : 0, IpAddress = string.Join(".", parts[3..]), Mac = v.AsMac(), LastSeenUtc = s.CollectedUtc });
        }
    }

    protected virtual async Task CollectPoeAsync(ISnmpTransport t, DeviceSnapshot s, CancellationToken ct)
    {
        var admin = await t.TryColumnAsync(Oids.PethPsePortAdminEnable, ct).ConfigureAwait(false);
        if (admin.Count == 0) return;
        s.ObservedCapabilities.Add(Capability.PoeMonitoring);
        var det = await t.TryColumnAsync(Oids.PethPsePortDetectionStatus, ct).ConfigureAwait(false);
        var cls = await t.TryColumnAsync(Oids.PethPsePortPowerClassifications, ct).ConfigureAwait(false);
        var groups = admin.Keys.Select(k => k.Split('.')[0]).Distinct().Count();
        foreach (var (k, v) in admin)
        {
            var parts = k.Split('.');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var grp) || !int.TryParse(parts[1], out var num)) continue;
            var port = MapPoePort(s, grp, num, groups);
            if (port == null) continue;
            port.PoeCapable = true;
            port.PoeAdminEnabled = v.AsLong() == 1;
            port.PoeStatus = det.TryGetValue(k, out var d) ? d.AsLong() switch
            {
                1 => "Disabled", 2 => "Searching", 3 => "Delivering power", 4 => "Fault", 5 => "Test", 6 => "Other fault", _ => "Unknown",
            } : "";
            if (cls.TryGetValue(k, out var c) && c.AsLong() is >= 1 and <= 5 and var cv) port.PoeClass = $"Class {cv - 1}";
        }
        double? budget = null, used = null;
        foreach (var (_, v) in await t.TryColumnAsync(Oids.PethMainPsePower, ct).ConfigureAwait(false)) budget = (budget ?? 0) + (v.AsLong() ?? 0);
        foreach (var (_, v) in await t.TryColumnAsync(Oids.PethMainPseConsumptionPower, ct).ConfigureAwait(false)) used = (used ?? 0) + (v.AsLong() ?? 0);
        s.PoeBudgetW = budget; s.PoeConsumedW = used;
        s.Limitations.Add("Per-port PoE watts are not part of POWER-ETHERNET-MIB; shown where the vendor adapter can read them.");
    }

    /// <summary>
    /// POWER-ETHERNET-MIB indexes ports by (group, port) which is not an ifIndex. Default mapping: group = stack unit,
    /// port = front-panel number among copper ports. Vendors with a documented mapping override this.
    /// </summary>
    protected virtual Port? MapPoePort(DeviceSnapshot s, int group, int portIndex, int groupCount) =>
        s.Ports.FirstOrDefault(p => p.IsPhysical && p.MediaType == PortMediaType.Rj45 && p.PortNumber == portIndex && (groupCount == 1 || p.Unit == group));

    /// <summary>Base health: ENTITY-SENSOR-MIB temperature sensors. Vendors add CPU/memory/fan/PSU.</summary>
    protected virtual async Task CollectHealthAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        var temps = await ReadEntitySensorCelsiusAsync(ctx.Snmp, ct).ConfigureAwait(false);
        if (temps.Count > 0) { s.TemperatureC = temps.Max(); s.ObservedCapabilities.Add(Capability.HealthMonitoring); }
    }

    protected static async Task<List<double>> ReadEntitySensorCelsiusAsync(ISnmpTransport t, CancellationToken ct)
    {
        var result = new List<double>();
        var type = await t.TryColumnAsync(Oids.EntPhySensorType, ct).ConfigureAwait(false);
        if (type.Count == 0) return result;
        var val = await t.TryColumnAsync(Oids.EntPhySensorValue, ct).ConfigureAwait(false);
        var scale = await t.TryColumnAsync(Oids.EntPhySensorScale, ct).ConfigureAwait(false);
        var prec = await t.TryColumnAsync(Oids.EntPhySensorPrecision, ct).ConfigureAwait(false);
        var st = await t.TryColumnAsync(Oids.EntPhySensorOperStatus, ct).ConfigureAwait(false);
        foreach (var (k, ty) in type)
        {
            if (ty.AsLong() != 8 || !val.TryGetValue(k, out var v) || v.AsLong() is not { } raw) continue;
            if (st.TryGetValue(k, out var o) && o.AsLong() != 1) continue;
            var p = prec.TryGetValue(k, out var pr) ? (int)(pr.AsLong() ?? 0) : 0;
            var sc = scale.TryGetValue(k, out var scv) ? scv.AsLong() ?? 9 : 9;
            var c = raw / Math.Pow(10, p) * Math.Pow(10, (sc - 9) * 3);
            if (c > -40 && c < 150) result.Add(c);
        }
        return result;
    }

    /// <summary>
    /// A port is treated as an uplink when evidence shows another switch behind it: an LLDP/CDP neighbor with bridge capability,
    /// an aggregation membership, a trunk carrying many MACs, or a very high MAC count. The MAC locator never reports an uplink as
    /// an endpoint's final location.
    /// </summary>
    protected virtual void DetectUplinks(DeviceSnapshot s)
    {
        foreach (var p in s.Ports.Where(p => p.IsPhysical || p.IfType == Oids.IfTypeLag))
        {
            var reasons = new List<string>();
            var nb = s.Neighbors.FirstOrDefault(n => n.LocalIfIndex == p.IfIndex);
            if (nb != null && (nb.RemoteCapabilities.Contains("Bridge") || nb.RemoteCapabilities.Contains("Router") || LooksLikeSwitchPlatform(nb.RemotePlatform)))
                reasons.Add($"{nb.Protocol} neighbor {nb.RemoteName} is a switch/router");
            if (p.EndpointCount >= 20) reasons.Add($"{p.EndpointCount} MAC addresses learned");
            if (p.Mode == SwitchportMode.Trunk && p.EndpointCount >= 3) reasons.Add("trunk carrying multiple endpoints");
            if (p.IfType == Oids.IfTypeLag) reasons.Add("link aggregation");
            if (reasons.Count > 0) { p.IsUplink = true; p.UplinkReason = string.Join("; ", reasons); }
        }
        var uplinks = s.Ports.Where(p => p.IsUplink).Select(p => p.IfIndex).ToHashSet();
        foreach (var m in s.Macs) m.OnUplink = uplinks.Contains(m.IfIndex);
    }

    protected static bool LooksLikeSwitchPlatform(string platform)
    {
        var l = platform.ToLowerInvariant();
        return l.Contains("switch") || l.Contains("catalyst") || l.Contains("nexus") || l.Contains("vrp") || l.Contains("cloudengine") || l.Contains("aruba") || l.Contains("procurve") || l.Contains("netgear") || l.Contains("ios");
    }

    // ---------------------------------------------------------------- cable tests & CLI

    public abstract CableTestSupport GetCableTestSupport(Device device, Port port);
    public abstract CableTestResult ParseCableTest(string raw, Device device, Port port);

    public virtual async Task<CableTestResult> RunCableTestAsync(AdapterContext ctx, Port port, CancellationToken ct = default)
    {
        var support = GetCableTestSupport(ctx.Device, port);
        var res = new CableTestResult { DeviceId = ctx.Device.Id, IfIndex = port.IfIndex, PortName = port.Name, Method = support.Method, Origin = ctx.Origin, TimestampUtc = ctx.UtcNow() };
        if (!support.CanRun) { res.Error = support.Explanation; return res; }
        if (ctx.OpenCli == null) { res.Error = "SSH credentials are required for cable diagnostics on this device."; return res; }
        await using var cli = await ctx.OpenCli(ct).ConfigureAwait(false);
        var steps = WithSessionPreamble(ctx, support.Steps);
        var raw = await cli.RunAsync(steps, TimeSpan.FromSeconds(90), ct).ConfigureAwait(false);
        var parsed = ParseCableTest(raw, ctx.Device, port);
        parsed.DeviceId = ctx.Device.Id; parsed.Origin = ctx.Origin; parsed.TimestampUtc = res.TimestampUtc; parsed.Method = support.Method;
        return parsed;
    }

    /// <summary>Read-only commands that give port-level evidence (status/err-disable, logs, port security, transceiver DOM).</summary>
    protected abstract IReadOnlyList<string> PortDetailCommands(Device device, Port port);
    public abstract PortCliDetail ParsePortDetail(IReadOnlyList<(string Command, string Output)> outputs, Port port);

    public virtual async Task<PortCliDetail?> ReadPortDetailAsync(AdapterContext ctx, Port port, CancellationToken ct = default)
    {
        if (ctx.OpenCli == null) return null;
        var cmds = PortDetailCommands(ctx.Device, port);
        if (cmds.Count == 0) return null;
        await using var cli = await ctx.OpenCli(ct).ConfigureAwait(false);
        var pre = WithSessionPreamble(ctx, Array.Empty<CliStep>());
        if (pre.Count > 0) await cli.RunAsync(pre, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        var outputs = new List<(string, string)>();
        foreach (var c in cmds)
        {
            ct.ThrowIfCancellationRequested();
            try { outputs.Add((c, CliText.Clean(await cli.RunAsync(new[] { new CliStep(c) }, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false)))); }
            catch (SshException e) when (e.Kind == SshErrorKind.CommandFailed || e.Kind == SshErrorKind.Timeout) { outputs.Add((c, "")); }
        }
        var detail = ParsePortDetail(outputs, port);
        foreach (var o in outputs) detail.Transcript.Add(o);
        return detail;
    }

    protected static double? Num(string s) => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>Adds "enable" (with password) for platforms that start in user EXEC mode.</summary>
    public virtual IReadOnlyList<CliStep> WithSessionPreamble(AdapterContext ctx, IReadOnlyList<CliStep> steps) => steps;

    public abstract IReadOnlyList<LibraryCommand> CommandLibrary(Device device);
    public abstract ChangePlan? PlanPortAdminState(Device device, Port port, bool enable);
    public abstract ChangePlan? PlanPortDescription(Device device, Port port, string description);
    public abstract ChangePlan? PlanPoeRestart(Device device, Port port);
    public abstract IReadOnlyList<CliStep>? ConfigBackupSteps(Device device);

    public virtual string ExtractConfiguration(string raw)
    {
        var lines = CliText.Clean(raw).Split('\n').ToList();
        // Drop the echoed commands and trailing prompt lines.
        while (lines.Count > 0 && (lines[^1].Trim() == "" || CliText.PromptPattern.IsMatch(lines[^1]))) lines.RemoveAt(lines.Count - 1);
        var start = lines.FindIndex(l => l.Contains("show running-config", StringComparison.OrdinalIgnoreCase) || l.Contains("display current-configuration", StringComparison.OrdinalIgnoreCase));
        if (start >= 0) lines = lines.Skip(start + 1).ToList();
        return string.Join("\n", lines).Trim('\n');
    }

    /// <summary>Description text is sent to a CLI: strip characters that would break or inject commands.</summary>
    protected static string SafeDescription(string d)
    {
        var clean = new string(d.Where(c => !char.IsControl(c) && c != '?' && c != '"' && c != '|' && c != '\\').ToArray()).Trim();
        return clean.Length > 64 ? clean[..64] : clean;
    }

    protected static CableTestResult NewResult(Device d, Port p, string raw) => new() { DeviceId = d.Id, IfIndex = p.IfIndex, PortName = p.Name, RawOutput = raw };

    protected static readonly IReadOnlyList<string> GenericManualSteps = new[]
    {
        "Inspect the patch cord at the switch and at the patch panel; reseat both connectors.",
        "Replace the patch cord with a known-good cable.",
        "Test the horizontal cable run with a handheld cable certifier/tester.",
        "Confirm the endpoint is powered on and its network interface is enabled.",
        "Move the endpoint to a known-good switch port (and a known-good endpoint to this port) to isolate port vs cable vs endpoint.",
    };
}

public static class VlanList
{
    public static string Compress(IEnumerable<int> vlans)
    {
        var v = vlans.Distinct().OrderBy(x => x).ToList();
        var parts = new List<string>();
        for (var i = 0; i < v.Count;)
        {
            var j = i;
            while (j + 1 < v.Count && v[j + 1] == v[j] + 1) j++;
            parts.Add(j > i + 1 ? $"{v[i]}-{v[j]}" : j == i + 1 ? $"{v[i]},{v[j]}" : $"{v[i]}");
            i = j + 1;
        }
        return string.Join(",", parts);
    }

    public static HashSet<int> Expand(string list)
    {
        var set = new HashSet<int>();
        foreach (var part in (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var r = part.Split('-');
            if (r.Length == 2 && int.TryParse(r[0], out var a) && int.TryParse(r[1], out var b))
                for (var i = Math.Max(1, a); i <= Math.Min(4094, b); i++) set.Add(i);
            else if (int.TryParse(part, out var x)) set.Add(x);
        }
        return set;
    }
}
