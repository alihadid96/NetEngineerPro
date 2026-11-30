using System.Globalization;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Vendors.Cisco;

/// <summary>
/// Cisco Catalyst (IOS / IOS-XE), Nexus (NX-OS), Cisco Business and Small Business managed switches.
/// References: docs/vendor-reference.md#cisco.
/// </summary>
public sealed class CiscoAdapter : VendorAdapterBase
{
    public const string EnterprisePrefix = "1.3.6.1.4.1.9.";
    public const string FamilyIos = "Catalyst IOS";
    public const string FamilyIosXe = "Catalyst IOS-XE";
    public const string FamilyNxos = "Nexus NX-OS";
    public const string FamilyCbs = "Cisco Business";
    public const string FamilySmb = "Cisco Small Business";

    // CISCO-PROCESS-MIB, CISCO-MEMORY-POOL-MIB, CISCO-ENVMON-MIB, CISCO-CDP-MIB
    public const string CpmCpuTotal5minRev = "1.3.6.1.4.1.9.9.109.1.1.1.1.8";
    public const string CiscoMemoryPoolUsed = "1.3.6.1.4.1.9.9.48.1.1.1.5";
    public const string CiscoMemoryPoolFree = "1.3.6.1.4.1.9.9.48.1.1.1.6";
    public const string CiscoEnvMonTemperatureValue = "1.3.6.1.4.1.9.9.13.1.3.1.3";
    public const string CiscoEnvMonFanState = "1.3.6.1.4.1.9.9.13.1.4.1.3";
    public const string CiscoEnvMonSupplyState = "1.3.6.1.4.1.9.9.13.1.5.1.3";
    public const string CdpCacheAddress = "1.3.6.1.4.1.9.9.23.1.2.1.1.4";
    public const string CdpCacheDeviceId = "1.3.6.1.4.1.9.9.23.1.2.1.1.6";
    public const string CdpCacheDevicePort = "1.3.6.1.4.1.9.9.23.1.2.1.1.7";
    public const string CdpCachePlatform = "1.3.6.1.4.1.9.9.23.1.2.1.1.8";

    // CISCO-VTP-MIB and CISCO-VLAN-MEMBERSHIP-MIB
    public const string VtpVlanName = "1.3.6.1.4.1.9.9.46.1.3.1.1.4";
    public const string VlanTrunkPortVlansEnabled = "1.3.6.1.4.1.9.9.46.1.6.1.1.4";
    public const string VlanTrunkPortNativeVlan = "1.3.6.1.4.1.9.9.46.1.6.1.1.5";
    public const string VlanTrunkPortDynamicStatus = "1.3.6.1.4.1.9.9.46.1.6.1.1.14";
    public const string VmVlan = "1.3.6.1.4.1.9.9.68.1.2.2.1.2";

    public override Vendor Vendor => Vendor.Cisco;
    public override string Name => "CiscoAdapter";

    public override VendorMatch? Detect(string sysObjectId, string sysDescr)
    {
        var oid = sysObjectId.TrimStart('.');
        var d = sysDescr ?? "";
        var isCisco = oid.StartsWith(EnterprisePrefix, StringComparison.Ordinal) || d.Contains("Cisco", StringComparison.OrdinalIgnoreCase);
        if (!isCisco) return null;
        if (d.Contains("NX-OS", StringComparison.OrdinalIgnoreCase)) return new(Vendor.Cisco, FamilyNxos, "sysDescr reports NX-OS");
        if (Regex.IsMatch(d, @"\bCBS\d{3}", RegexOptions.IgnoreCase) || d.Contains("Cisco Business", StringComparison.OrdinalIgnoreCase)) return new(Vendor.Cisco, FamilyCbs, "Cisco Business series");
        if (Regex.IsMatch(d, @"\bS[GFX]\d{3}", RegexOptions.IgnoreCase)) return new(Vendor.Cisco, FamilySmb, "Cisco Small Business series");
        if (d.Contains("IOS-XE", StringComparison.OrdinalIgnoreCase) || d.Contains("IOS XE", StringComparison.OrdinalIgnoreCase) || d.Contains("IOSXE", StringComparison.OrdinalIgnoreCase))
            return new(Vendor.Cisco, FamilyIosXe, "sysDescr reports IOS-XE");
        if (d.Contains("IOS", StringComparison.Ordinal)) return new(Vendor.Cisco, FamilyIos, "sysDescr reports IOS");
        if (oid.StartsWith(EnterprisePrefix, StringComparison.Ordinal)) return new(Vendor.Cisco, FamilyIos, "Cisco enterprise OID (9)");
        return null;
    }

    static readonly Regex VersionRx = new(@"Version\s+([\w\.\(\)\-:]+)", RegexOptions.Compiled);

    protected override void ParseIdentity(DeviceSnapshot s)
    {
        s.OperatingSystem = s.Family switch { FamilyNxos => "NX-OS", FamilyIosXe => "IOS-XE", FamilyIos => "IOS", FamilyCbs or FamilySmb => "Cisco Business/SMB firmware", _ => "" };
        var m = VersionRx.Match(s.SysDescr);
        if (m.Success && (string.IsNullOrEmpty(s.FirmwareVersion) || s.Family is FamilyIos or FamilyIosXe or FamilyNxos)) s.FirmwareVersion = m.Groups[1].Value.TrimEnd(',');
        if (string.IsNullOrEmpty(s.Model))
        {
            var cbs = Regex.Match(s.SysDescr, @"\b((?:CBS|SG|SF|SX)\d{3}[\w\-]*)", RegexOptions.IgnoreCase);
            if (cbs.Success) s.Model = cbs.Groups[1].Value;
        }
    }

    protected override async Task CollectHealthAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        await base.CollectHealthAsync(ctx, s, ct).ConfigureAwait(false);
        var t = ctx.Snmp;
        var cpu = await t.TryColumnAsync(CpmCpuTotal5minRev, ct).ConfigureAwait(false);
        if (cpu.Count > 0) s.CpuPercent = cpu.Values.Average(v => (double)(v.AsLong() ?? 0));
        var used = await t.TryColumnAsync(CiscoMemoryPoolUsed, ct).ConfigureAwait(false);
        var free = await t.TryColumnAsync(CiscoMemoryPoolFree, ct).ConfigureAwait(false);
        if (used.TryGetValue("1", out var u) && free.TryGetValue("1", out var f) && (u.AsLong() + f.AsLong()) is > 0 and var tot)
            s.MemoryPercent = Math.Round(100.0 * (u.AsLong() ?? 0) / tot, 1);
        if (s.TemperatureC == null)
        {
            var temps = await t.TryColumnAsync(CiscoEnvMonTemperatureValue, ct).ConfigureAwait(false);
            if (temps.Count > 0) s.TemperatureC = temps.Values.Max(v => (double)(v.AsLong() ?? 0));
        }
        s.FanStatus = EnvState(await t.TryColumnAsync(CiscoEnvMonFanState, ct).ConfigureAwait(false));
        s.PowerSupplyStatus = EnvState(await t.TryColumnAsync(CiscoEnvMonSupplyState, ct).ConfigureAwait(false));
        if (s.CpuPercent != null || s.MemoryPercent != null) s.ObservedCapabilities.Add(Capability.HealthMonitoring);
        else s.Limitations.Add("CISCO-PROCESS-MIB / CISCO-MEMORY-POOL-MIB not available: CPU and memory reported as Not Available.");
    }

    /// <summary>CiscoEnvMonState: 1 normal, 2 warning, 3 critical, 4 shutdown, 5 notPresent, 6 notFunctioning.</summary>
    static string EnvState(Dictionary<string, SnmpValue> states)
    {
        var present = states.Values.Select(v => v.AsLong()).Where(v => v != 5).ToList();
        if (present.Count == 0) return "";
        if (present.Any(v => v is 3 or 4 or 6)) return "Failed";
        if (present.Any(v => v == 2)) return "Warning";
        return "OK";
    }

    protected override async Task CollectNeighborsAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        await base.CollectNeighborsAsync(ctx, s, ct).ConfigureAwait(false);
        var t = ctx.Snmp;
        var dev = await t.TryColumnAsync(CdpCacheDeviceId, ct).ConfigureAwait(false);
        if (dev.Count == 0) return;
        s.ObservedCapabilities.Add(Capability.Cdp);
        var port = await t.TryColumnAsync(CdpCacheDevicePort, ct).ConfigureAwait(false);
        var plat = await t.TryColumnAsync(CdpCachePlatform, ct).ConfigureAwait(false);
        var addr = await t.TryColumnAsync(CdpCacheAddress, ct).ConfigureAwait(false);
        foreach (var (k, v) in dev)
        {
            var ifIndex = int.TryParse(k.Split('.')[0], out var i) ? i : 0;
            var local = s.Ports.FirstOrDefault(p => p.IfIndex == ifIndex);
            var ip = addr.TryGetValue(k, out var a) && a.Bytes is { Length: 4 } b ? string.Join(".", b) : "";
            var link = new NeighborLink
            {
                Protocol = NeighborProtocol.Cdp, LocalIfIndex = ifIndex, LocalPort = local?.Name ?? ifIndex.ToString(CultureInfo.InvariantCulture),
                RemoteName = v.AsString().Trim(), RemotePort = port.TryGetValue(k, out var rp) ? rp.AsString().Trim() : "",
                RemotePlatform = plat.TryGetValue(k, out var pl) ? pl.AsString().Trim() : "", RemoteAddress = ip, LastSeenUtc = s.CollectedUtc,
            };
            s.Neighbors.Add(link);
            if (local != null && string.IsNullOrEmpty(local.NeighborName))
            {
                local.NeighborName = link.RemoteName; local.NeighborPort = link.RemotePort; local.NeighborProtocol = "CDP"; local.NeighborPlatform = link.RemotePlatform;
            }
        }
    }

    /// <summary>Catalyst does not implement Q-BRIDGE-MIB; VLANs, access VLANs and trunks come from CISCO-VTP-MIB / CISCO-VLAN-MEMBERSHIP-MIB.</summary>
    protected override async Task CollectVlansAsync(ISnmpTransport t, DeviceSnapshot s, Dictionary<int, int> bp2if, CancellationToken ct)
    {
        await base.CollectVlansAsync(t, s, bp2if, ct).ConfigureAwait(false);
        if (s.Vlans.Count > 0 && s.Ports.Any(p => p.Mode != SwitchportMode.Unknown)) return;
        var names = await t.TryColumnAsync(VtpVlanName, ct).ConfigureAwait(false);
        foreach (var (k, v) in names)
            if (int.TryParse(k.Split('.').Last(), out var vid) && s.Vlans.All(x => x.VlanId != vid)) s.Vlans.Add(new Vlan { VlanId = vid, Name = v.AsString().Trim() });
        if (names.Count == 0) return;
        s.Limitations.RemoveAll(l => l.StartsWith("Q-BRIDGE-MIB VLAN"));
        s.ObservedCapabilities.Add(Capability.VlanMonitoring);
        var trunk = await t.TryColumnAsync(VlanTrunkPortDynamicStatus, ct).ConfigureAwait(false);
        var native = await t.TryColumnAsync(VlanTrunkPortNativeVlan, ct).ConfigureAwait(false);
        var enabled = await t.TryColumnAsync(VlanTrunkPortVlansEnabled, ct).ConfigureAwait(false);
        var access = await t.TryColumnAsync(VmVlan, ct).ConfigureAwait(false);
        foreach (var p in s.Ports.Where(p => p.IsPhysical || p.IfType == Oids.IfTypeLag))
        {
            var key = p.IfIndex.ToString(CultureInfo.InvariantCulture);
            if (trunk.TryGetValue(key, out var ts) && ts.AsLong() == 1)
            {
                p.Mode = SwitchportMode.Trunk;
                p.NativeVlan = native.TryGetValue(key, out var nv) ? (int?)nv.AsLong() : null;
                if (enabled.TryGetValue(key, out var bm) && bm.Bytes != null)
                    p.AllowedVlans = VlanList.Compress(PortBitmap(bm.Bytes).Select(b => b - 1).Where(v => v is > 0 and < 1024));
            }
            else if (access.TryGetValue(key, out var av) && av.AsLong() is { } vid)
            {
                p.Mode = SwitchportMode.Access; p.AccessVlan = (int)vid; p.NativeVlan = null;
            }
        }
    }

    // "  10    0011.2233.4455    DYNAMIC     Gi1/0/5"
    static readonly Regex MacLine = new(@"^\s*(\d+)\s+([0-9a-f]{4}\.[0-9a-f]{4}\.[0-9a-f]{4})\s+(DYNAMIC|dynamic|STATIC|static)\s+(\S+)", RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>On Catalyst IOS the BRIDGE-MIB is indexed per VLAN (community@vlan), so the MAC table is read over the CLI.</summary>
    protected override async Task MacTableCliFallbackAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        if (ctx.OpenCli == null || s.Family is not (FamilyIos or FamilyIosXe or FamilyNxos)) return;
        try
        {
            await using var cli = await ctx.OpenCli(ct).ConfigureAwait(false);
            var text = await cli.RunAsync(new[] { new CliStep("terminal length 0"), new CliStep("show mac address-table dynamic") }, TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
            ParseMacTable(text, s);
            if (s.Macs.Count > 0) { s.ObservedCapabilities.Add(Capability.MacTable); s.Limitations.RemoveAll(l => l.StartsWith("MAC address table")); }
        }
        catch (SshException e) { s.Limitations.Add($"MAC table CLI fallback failed: {e.Message}"); }
    }

    public static void ParseMacTable(string text, DeviceSnapshot s)
    {
        foreach (Match m in MacLine.Matches(CliText.Clean(text)))
        {
            var portName = m.Groups[4].Value;
            var port = s.Ports.FirstOrDefault(p => p.Name.Equals(portName, StringComparison.OrdinalIgnoreCase) || Abbrev(p.Name).Equals(portName, StringComparison.OrdinalIgnoreCase));
            if (port == null) continue;
            s.Macs.Add(new MacEntry { Mac = MacAddress.Normalize(m.Groups[2].Value), Vlan = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), IfIndex = port.IfIndex, PortName = port.Name, FirstSeenUtc = s.CollectedUtc, LastSeenUtc = s.CollectedUtc });
        }
        foreach (var g in s.Macs.GroupBy(m => m.IfIndex))
        {
            var port = s.Ports.FirstOrDefault(p => p.IfIndex == g.Key);
            if (port != null) port.EndpointCount = g.Select(m => m.Mac).Distinct().Count();
        }
    }

    protected override PortMediaType GuessMedia(Port p)
    {
        // Catalyst uplink/network modules: GigabitEthernet<member>/1/<n> are SFP slots.
        if (Regex.IsMatch(p.Name, @"^Gi(gabitEthernet)?\d+/1/\d+$", RegexOptions.IgnoreCase)) return PortMediaType.Sfp;
        return base.GuessMedia(p);
    }

    protected override bool IsManagementPort(Port p) =>
        base.IsManagementPort(p) || Regex.IsMatch(p.Name, @"^(GigabitEthernet0/0|Gi0/0|mgmt0)$", RegexOptions.IgnoreCase);

    // ---------------------------------------------------------------- cable diagnostics

    public override CableTestSupport GetCableTestSupport(Device device, Port port)
    {
        var family = Detect(device.SysObjectId, device.SysDescr)?.Family ?? "";
        if (port.MediaType != PortMediaType.Rj45)
            return new CableTestSupport { Level = CapabilityLevel.NotSupported, Explanation = "TDR applies to copper (RJ45) ports only. Use transceiver (DOM) diagnostics for fiber ports.", ManualInstructions = FiberManual };
        var ifName = port.Name;
        return family switch
        {
            FamilyIos or FamilyIosXe => new CableTestSupport
            {
                Level = CapabilityLevel.FullySupported, Disruptive = true, Method = "Cisco TDR (test cable-diagnostics tdr)",
                Explanation = "Runs Time Domain Reflectometry on all four pairs. On most Catalyst platforms the link goes down for several seconds while the test runs.",
                Steps = new[]
                {
                    new CliStep("terminal length 0"),
                    new CliStep($"test cable-diagnostics tdr interface {ifName}", WaitAfterMs: 9000),
                    new CliStep($"show cable-diagnostics tdr interface {ifName}"),
                },
            },
            FamilyCbs or FamilySmb => new CableTestSupport
            {
                Level = CapabilityLevel.NotYetVerified, Disruptive = true, Method = "Cisco Business TDR (test cable-diagnostics tdr)",
                Explanation = "Documented for Cisco Business/Small Business CLI; output format has not been verified on hardware in this release. The link is interrupted during the test.",
                Steps = new[] { new CliStep($"test cable-diagnostics tdr interface {ifName}", WaitAfterMs: 6000) },
            },
            FamilyNxos => new CableTestSupport { Level = CapabilityLevel.NotYetVerified, Explanation = "Remote cable diagnostics on Nexus NX-OS have not been verified for this release; follow the manual procedure.", ManualInstructions = GenericManualSteps },
            _ => new CableTestSupport { Level = CapabilityLevel.NotYetVerified, Explanation = "Unknown Cisco family.", ManualInstructions = GenericManualSteps },
        };
    }

    static readonly IReadOnlyList<string> FiberManual = new[]
    {
        "Read the transceiver DOM values (RX/TX power, temperature) on both ends of the link.",
        "Clean both fiber connectors with an approved cleaning tool and re-seat the transceivers.",
        "Swap the patch cord; test the link with an optical power meter or light source.",
        "Confirm both transceivers are the same type/wavelength and supported by the platform.",
    };

    // Catalyst: "Gi1/0/1  1000M Pair A  2  +/- 4  meters Pair A  Normal" and continuation lines "Pair B ...".
    static readonly Regex TdrLine = new(@"Pair\s+([A-D])\s+(N/A|\d+)\s*(?:\+/-\s*(\d+))?\s*(?:meters|m)?\s+(?:(?:Pair\s+[A-D]|N/A)\s+)?([A-Za-z][A-Za-z \-]*?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
    // Cisco Business: "gi1/0/1   Open    12"
    static readonly Regex CbsLine = new(@"^\s*\S+\s+(OK|Open|Short|No cable|Open Cable|Short Cable|Impedance Mismatch|Not tested|Fail)\s*(\d+)?", RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

    public override CableTestResult ParseCableTest(string raw, Device device, Port port)
    {
        var text = CliText.Clean(raw);
        var r = NewResult(device, port, text);
        foreach (Match m in TdrLine.Matches(text))
        {
            var status = MapStatus(m.Groups[4].Value);
            double? len = double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var l) ? l : null;
            double? acc = double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) ? a : null;
            if (r.Pairs.Any(p => p.Pair == m.Groups[1].Value)) continue;
            r.Pairs.Add(new CablePair
            {
                Pair = m.Groups[1].Value, Status = status, AccuracyMeters = acc,
                LengthMeters = status == CablePairStatus.Normal ? len : null,
                FaultDistanceMeters = status is CablePairStatus.Open or CablePairStatus.Short or CablePairStatus.ImpedanceMismatch ? len : null,
            });
        }
        if (r.Pairs.Count == 0)
        {
            var c = CbsLine.Match(text);
            if (c.Success)
            {
                var st = MapStatus(c.Groups[1].Value);
                double? len = double.TryParse(c.Groups[2].Value, out var l) ? l : null;
                r.Pairs.Add(new CablePair { Pair = "All", Status = st, LengthMeters = st == CablePairStatus.Normal ? len : null, FaultDistanceMeters = st != CablePairStatus.Normal ? len : null });
            }
        }
        r.Completed = r.Pairs.Count > 0 && r.Pairs.All(p => p.Status is not (CablePairStatus.NotCompleted or CablePairStatus.Unknown or CablePairStatus.NotSupported));
        var normals = r.Pairs.Where(p => p.Status == CablePairStatus.Normal && p.LengthMeters != null).ToList();
        if (normals.Count > 0) r.CableLengthMeters = normals.Max(p => p.LengthMeters);
        if (r.Pairs.Count == 0) r.Error = text.Contains("not supported", StringComparison.OrdinalIgnoreCase) ? "The switch reports TDR is not supported on this interface." : "No TDR result could be parsed from the switch output.";
        return r;
    }

    static CablePairStatus MapStatus(string s)
    {
        var l = s.Trim().ToLowerInvariant();
        if (l.StartsWith("normal") || l == "ok") return CablePairStatus.Normal;
        if (l.StartsWith("open") || l == "no cable") return CablePairStatus.Open;
        if (l.StartsWith("short")) return CablePairStatus.Short;
        if (l.StartsWith("impedance")) return CablePairStatus.ImpedanceMismatch;
        if (l.Contains("crosstalk")) return CablePairStatus.Crosstalk;
        if (l.StartsWith("not completed") || l.StartsWith("not tested") || l.StartsWith("fail")) return CablePairStatus.NotCompleted;
        if (l.StartsWith("not supported")) return CablePairStatus.NotSupported;
        return CablePairStatus.Unknown;
    }

    // ---------------------------------------------------------------- port detail (read-only CLI)

    protected override IReadOnlyList<string> PortDetailCommands(Device device, Port port)
    {
        var fam = Detect(device.SysObjectId, device.SysDescr)?.Family;
        var list = new List<string> { "terminal length 0", $"show interfaces {port.Name} status" };
        if (fam is FamilyIos or FamilyIosXe) list.Add($"show port-security interface {port.Name}");
        list.Add($"show logging | include {ShortName(port.Name)}");
        if (port.MediaType != PortMediaType.Rj45 && port.MediaType != PortMediaType.Management) list.Add($"show interfaces {port.Name} transceiver");
        if (port.PoeCapable == true && fam is FamilyIos or FamilyIosXe) list.Add($"show power inline {port.Name}");
        return list;
    }

    /// <summary>Gi1/0/5 style short name used in Cisco log messages ("Interface GigabitEthernet1/0/5, changed state to down").</summary>
    public static string ShortName(string ifName)
    {
        var m = Regex.Match(ifName, @"^([A-Za-z]+?)(\d.*)$");
        return m.Success && m.Groups[1].Value.Length > 2 ? m.Groups[2].Value : ifName;
    }

    public override PortCliDetail ParsePortDetail(IReadOnlyList<(string Command, string Output)> outputs, Port port)
    {
        var d = new PortCliDetail();
        foreach (var (cmd, outText) in outputs)
        {
            if (cmd.Contains(" status"))
            {
                var line = outText.Split('\n').FirstOrDefault(l => StartsWithPort(l, port.Name)) ?? "";
                d.StatusText = line.Trim();
                if (line.Contains("err-disabled", StringComparison.OrdinalIgnoreCase)) d.ErrDisabled = true;
                else if (line.Length > 0) d.ErrDisabled = false;
            }
            else if (cmd.StartsWith("show port-security"))
            {
                var m = Regex.Match(outText, @"Port Status\s*:\s*(\S+)", RegexOptions.IgnoreCase);
                if (m.Success) d.PortSecurityViolation = m.Groups[1].Value.Contains("shutdown", StringComparison.OrdinalIgnoreCase) || m.Groups[1].Value.Contains("violation", StringComparison.OrdinalIgnoreCase);
                var v = Regex.Match(outText, @"Security Violation Count\s*:\s*(\d+)", RegexOptions.IgnoreCase);
                if (v.Success && int.Parse(v.Groups[1].Value, CultureInfo.InvariantCulture) > 0 && d.PortSecurityViolation != true) d.PortSecurityViolation ??= false;
            }
            else if (cmd.StartsWith("show logging"))
            {
                foreach (var l in outText.Split('\n').Where(l => l.Contains('%')).TakeLast(15)) d.RecentLogLines.Add(l.Trim());
                if (d.RecentLogLines.Any(l => l.Contains("ERR_DISABLE", StringComparison.OrdinalIgnoreCase)))
                {
                    d.ErrDisabled = true;
                    var reason = Regex.Match(string.Join("\n", d.RecentLogLines), @"%PM-4-ERR_DISABLE:\s*(\S+)\s+error detected", RegexOptions.IgnoreCase);
                    if (reason.Success) d.ErrDisabledReason = reason.Groups[1].Value;
                }
                if (d.RecentLogLines.Any(l => l.Contains("PSECURE_VIOLATION", StringComparison.OrdinalIgnoreCase))) d.PortSecurityViolation = true;
                if (d.RecentLogLines.Any(l => l.Contains("DOT1X-5-FAIL", StringComparison.OrdinalIgnoreCase) || l.Contains("AUTHMGR-5-FAIL", StringComparison.OrdinalIgnoreCase))) d.Dot1xFailed = true;
            }
            else if (cmd.EndsWith(" transceiver"))
            {
                // Port  Temperature(C)  Voltage(V)  Current(mA)  Tx Power(dBm)  Rx Power(dBm); values may be followed by alarm flags (++ + - --).
                foreach (var line in outText.Split('\n'))
                {
                    var tok = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(t => t is not ("++" or "+" or "-" or "--")).ToList();
                    if (tok.Count < 6 || !StartsWithPort(line, port.Name)) continue;
                    var nums = tok.Skip(1).Take(5).Select(Num).ToList();
                    if (nums.Any(n => n == null)) continue;
                    d.SfpTemperatureC = nums[0]; d.SfpVoltage = nums[1]; d.SfpBiasMa = nums[2]; d.TxPowerDbm = nums[3]; d.RxPowerDbm = nums[4];
                    break;
                }
            }
            else if (cmd.StartsWith("show power inline"))
            {
                var row = outText.Split('\n').FirstOrDefault(l => StartsWithPort(l, port.Name));
                if (row != null)
                {
                    d.PoeDetail = row.Trim();
                    var f = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (f.Length >= 4) d.PoeWatts = Num(f[3]);
                }
            }
        }
        return d;
    }

    static bool StartsWithPort(string line, string ifName)
    {
        var first = line.TrimStart().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return first.Equals(ifName, StringComparison.OrdinalIgnoreCase) || first.Equals(Abbrev(ifName), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>GigabitEthernet1/0/5 → Gi1/0/5 (the form used in "show interfaces status" and "show power inline").</summary>
    public static string Abbrev(string ifName)
    {
        var m = Regex.Match(ifName, @"^([A-Za-z]+)(\d.*)$");
        if (!m.Success) return ifName;
        var t = m.Groups[1].Value.ToLowerInvariant();
        var p = t switch
        {
            "gigabitethernet" => "Gi", "fastethernet" => "Fa", "tengigabitethernet" => "Te", "twentyfivegige" => "Twe", "fortygigabitethernet" => "Fo",
            "hundredgige" => "Hu", "twogigabitethernet" => "Tw", "fivegigabitethernet" => "Fi", "port-channel" => "Po", "ethernet" => "Eth", _ => m.Groups[1].Value,
        };
        return p + m.Groups[2].Value;
    }

    // ---------------------------------------------------------------- command library & changes

    public override IReadOnlyList<LibraryCommand> CommandLibrary(Device device)
    {
        var nx = Detect(device.SysObjectId, device.SysDescr)?.Family == FamilyNxos;
        var list = new List<LibraryCommand>
        {
            new(CommandCategory.InterfaceInformation, "Interface status summary", "show interfaces status"),
            new(CommandCategory.InterfaceInformation, "Interface details and counters", "show interfaces {if}", NeedsInterface: true),
            new(CommandCategory.InterfaceInformation, "Interface error counters", nx ? "show interface counters errors" : "show interfaces counters errors"),
            new(CommandCategory.VlanInformation, "VLAN summary", "show vlan brief"),
            new(CommandCategory.VlanInformation, "Trunk ports", nx ? "show interface trunk" : "show interfaces trunk"),
            new(CommandCategory.VlanInformation, "Switchport configuration", nx ? "show interface {if} switchport" : "show interfaces {if} switchport", NeedsInterface: true),
            new(CommandCategory.MacAddressTables, "MAC address table", "show mac address-table"),
            new(CommandCategory.MacAddressTables, "MAC addresses on interface", "show mac address-table interface {if}", NeedsInterface: true),
            new(CommandCategory.ArpTables, "ARP table", nx ? "show ip arp" : "show ip arp"),
            new(CommandCategory.NeighborDiscovery, "LLDP neighbors", "show lldp neighbors detail"),
            new(CommandCategory.NeighborDiscovery, "CDP neighbors", "show cdp neighbors detail"),
            new(CommandCategory.SystemHealth, "Software version", "show version"),
            new(CommandCategory.SystemHealth, "Hardware inventory", "show inventory"),
            new(CommandCategory.SystemHealth, "CPU utilization", nx ? "show system resources" : "show processes cpu sorted"),
            new(CommandCategory.SystemHealth, "Environment (fans, power, temperature)", nx ? "show environment" : "show environment all"),
            new(CommandCategory.SystemHealth, "System log", "show logging"),
            new(CommandCategory.SpanningTree, "Spanning tree summary", "show spanning-tree summary"),
            new(CommandCategory.SpanningTree, "Spanning tree detail", "show spanning-tree"),
            new(CommandCategory.LinkAggregation, nx ? "Port-channel summary" : "EtherChannel summary", nx ? "show port-channel summary" : "show etherchannel summary"),
            new(CommandCategory.PoeDiagnostics, "PoE status", "show power inline"),
            new(CommandCategory.OpticalDiagnostics, "Transceiver DOM values", nx ? "show interface transceiver details" : "show interfaces transceiver"),
            new(CommandCategory.OpticalDiagnostics, "Transceiver on interface", nx ? "show interface {if} transceiver details" : "show interfaces {if} transceiver", NeedsInterface: true),
            new(CommandCategory.CableDiagnostics, "Show last TDR result", "show cable-diagnostics tdr interface {if}", NeedsInterface: true),
            new(CommandCategory.CableDiagnostics, "Run TDR test (interrupts the link)", "test cable-diagnostics tdr interface {if}", ReadOnly: false, NeedsInterface: true),
            new(CommandCategory.ConfigurationBackup, "Running configuration", "show running-config"),
            new(CommandCategory.ConfigurationBackup, "Startup configuration", "show startup-config"),
        };
        return list;
    }

    static ChangePlan Plan(Device d, Port p, string title, string[] body, string[] rollback, bool disruptive, string impact) => new()
    {
        Title = title, Device = d.ToString(), Interface = p.Name, Disruptive = disruptive, ServiceImpact = impact, Verification = CapabilityLevel.FullySupported,
        Steps = new[] { new CliStep("configure terminal"), new CliStep($"interface {p.Name}") }.Concat(body.Select(b => new CliStep(b))).Append(new CliStep("end")).ToList(),
        RollbackSteps = new[] { new CliStep("configure terminal"), new CliStep($"interface {p.Name}") }.Concat(rollback.Select(b => new CliStep(b))).Append(new CliStep("end")).ToList(),
        VerifySteps = new[] { new CliStep($"show interfaces {p.Name} status") },
    };

    public override ChangePlan? PlanPortAdminState(Device device, Port port, bool enable) =>
        Plan(device, port, enable ? "Enable port" : "Disable port", new[] { enable ? "no shutdown" : "shutdown" }, new[] { enable ? "shutdown" : "no shutdown" },
             !enable, enable ? "The port will come up and the connected endpoint will regain connectivity." : "The connected endpoint loses connectivity until the port is re-enabled.");

    public override ChangePlan? PlanPortDescription(Device device, Port port, string description)
    {
        var desc = SafeDescription(description);
        var old = SafeDescription(port.Alias);
        return Plan(device, port, "Edit port description", new[] { desc.Length == 0 ? "no description" : $"description {desc}" },
                    new[] { old.Length == 0 ? "no description" : $"description {old}" }, false, "No traffic impact.");
    }

    public override ChangePlan? PlanPoeRestart(Device device, Port port)
    {
        var fam = Detect(device.SysObjectId, device.SysDescr)?.Family;
        if (fam is not (FamilyIos or FamilyIosXe)) return null;
        return Plan(device, port, "Restart PoE", new[] { "power inline never", "power inline auto" }, new[] { "power inline auto" }, true,
                    "The powered device (camera, access point, phone) loses power and reboots.");
    }

    public override IReadOnlyList<CliStep>? ConfigBackupSteps(Device device) => new[] { new CliStep("terminal length 0"), new CliStep("show running-config") };

    // ---------------------------------------------------------------- compatibility database

    static readonly string[] Refs =
    {
        "Cisco IOS Interface and Hardware Component Command Reference: test cable-diagnostics tdr / show cable-diagnostics tdr",
        "CISCO-PROCESS-MIB, CISCO-MEMORY-POOL-MIB, CISCO-ENVMON-MIB, CISCO-CDP-MIB (Cisco SNMP Object Navigator)",
        "RFC 2863 IF-MIB, RFC 4188 BRIDGE-MIB, RFC 4363 Q-BRIDGE-MIB, RFC 3621 POWER-ETHERNET-MIB, IEEE 802.1AB LLDP-MIB",
    };

    public override IEnumerable<CompatibilityEntry> Compatibility => new[]
    {
        Entry(FamilyIos, "", "Catalyst 2960/3560/3750 and other IOS switches", (Capability.Tdr, CapabilityLevel.FullySupported), (Capability.CableDiagnostics, CapabilityLevel.FullySupported), (Capability.CableFaultDistance, CapabilityLevel.FullySupported), (Capability.PoeManagement, CapabilityLevel.FullySupported)),
        Entry(FamilyIosXe, "", "Catalyst 9200/9300/9400/3650/3850 (IOS-XE)", (Capability.Tdr, CapabilityLevel.FullySupported), (Capability.CableDiagnostics, CapabilityLevel.FullySupported), (Capability.CableFaultDistance, CapabilityLevel.FullySupported), (Capability.PoeManagement, CapabilityLevel.FullySupported), (Capability.RestApi, CapabilityLevel.NotYetVerified)),
        Entry(FamilyNxos, "", "Nexus data-center switches; TDR not verified", (Capability.Tdr, CapabilityLevel.NotYetVerified), (Capability.CableDiagnostics, CapabilityLevel.NotYetVerified), (Capability.CableFaultDistance, CapabilityLevel.NotYetVerified), (Capability.PoeMonitoring, CapabilityLevel.NotSupported), (Capability.PoeManagement, CapabilityLevel.NotSupported), (Capability.RestApi, CapabilityLevel.NotYetVerified)),
        Entry(FamilyCbs, "", "Cisco Business 250/350 series", (Capability.Tdr, CapabilityLevel.NotYetVerified), (Capability.CableDiagnostics, CapabilityLevel.PartiallySupported), (Capability.CableFaultDistance, CapabilityLevel.NotYetVerified), (Capability.PoeManagement, CapabilityLevel.NotYetVerified), (Capability.Ssh, CapabilityLevel.PartiallySupported)),
        Entry(FamilySmb, "", "Cisco Small Business 200/300/500 series", (Capability.Tdr, CapabilityLevel.NotYetVerified), (Capability.CableDiagnostics, CapabilityLevel.PartiallySupported), (Capability.CableFaultDistance, CapabilityLevel.NotYetVerified), (Capability.PoeManagement, CapabilityLevel.NotYetVerified), (Capability.Ssh, CapabilityLevel.PartiallySupported)),
    };

    CompatibilityEntry Entry(string family, string model, string notes, params (Capability, CapabilityLevel)[] specific)
    {
        var caps = new Dictionary<Capability, CapabilityLevel>
        {
            [Capability.SnmpV1] = CapabilityLevel.FullySupported, [Capability.SnmpV2c] = CapabilityLevel.FullySupported, [Capability.SnmpV3] = CapabilityLevel.FullySupported,
            [Capability.Ssh] = CapabilityLevel.FullySupported, [Capability.RestApi] = CapabilityLevel.NotSupported,
            [Capability.InterfaceMonitoring] = CapabilityLevel.FullySupported, [Capability.HealthMonitoring] = CapabilityLevel.FullySupported,
            [Capability.VlanMonitoring] = CapabilityLevel.FullySupported, [Capability.MacTable] = CapabilityLevel.PartiallySupported,
            [Capability.Lldp] = CapabilityLevel.FullySupported, [Capability.Cdp] = CapabilityLevel.FullySupported,
            [Capability.PoeMonitoring] = CapabilityLevel.PartiallySupported, [Capability.OpticalDiagnostics] = CapabilityLevel.PartiallySupported,
            [Capability.ConfigBackup] = CapabilityLevel.FullySupported, [Capability.ConfigRestore] = CapabilityLevel.NotYetVerified,
            [Capability.ConfigManagement] = CapabilityLevel.PartiallySupported, [Capability.FlowTelemetry] = CapabilityLevel.NotYetVerified,
        };
        foreach (var (c, l) in specific) caps[c] = l;
        return new CompatibilityEntry { Vendor = Vendor.Cisco, Family = family, ModelPattern = model, Capabilities = caps, Notes = notes + ". VLANs via CISCO-VTP-MIB; the MAC table is read with 'show mac address-table dynamic' when the BRIDGE-MIB (per-VLAN context) returns nothing.", References = Refs };
    }
}
