using System.Globalization;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Vendors.Huawei;

/// <summary>
/// Huawei S Series and CloudEngine switches running VRP. References: docs/vendor-reference.md#huawei.
/// </summary>
public sealed class HuaweiAdapter : VendorAdapterBase
{
    public const string EnterprisePrefix = "1.3.6.1.4.1.2011.";
    public const string FamilyS = "S Series (VRP)";
    public const string FamilyCe = "CloudEngine (VRP)";

    // HUAWEI-ENTITY-EXTENT-MIB hwEntityStateTable, indexed by entPhysicalIndex
    public const string HwEntityCpuUsage = "1.3.6.1.4.1.2011.5.25.31.1.1.1.1.5";
    public const string HwEntityMemUsage = "1.3.6.1.4.1.2011.5.25.31.1.1.1.1.7";
    public const string HwEntityTemperature = "1.3.6.1.4.1.2011.5.25.31.1.1.1.1.11";

    public override Vendor Vendor => Vendor.Huawei;
    public override string Name => "HuaweiAdapter";

    public override VendorMatch? Detect(string sysObjectId, string sysDescr)
    {
        var oid = sysObjectId.TrimStart('.');
        var d = sysDescr ?? "";
        var isHuawei = oid.StartsWith(EnterprisePrefix, StringComparison.Ordinal) || d.Contains("Huawei", StringComparison.OrdinalIgnoreCase) || d.Contains("Versatile Routing Platform", StringComparison.OrdinalIgnoreCase);
        if (!isHuawei) return null;
        if (d.Contains("CloudEngine", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(d, @"\bCE\d{4,5}", RegexOptions.IgnoreCase))
            return new(Vendor.Huawei, FamilyCe, "CloudEngine in sysDescr");
        return new(Vendor.Huawei, FamilyS, oid.StartsWith(EnterprisePrefix) ? "Huawei enterprise OID (2011)" : "Huawei VRP in sysDescr");
    }

    // "VRP (R) software, Version 5.170 (S5735 V200R021C10SPC600)"
    static readonly Regex VrpVersion = new(@"Version\s+([\d\.]+)\s*\(([\w\-]+)\s+(V\d{3}R\d{3}\w*)\)", RegexOptions.Compiled);
    static readonly Regex ModelLine = new(@"^\s*((?:S|CE)\d{4,5}[\w\-]*)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);

    protected override void ParseIdentity(DeviceSnapshot s)
    {
        var m = VrpVersion.Match(s.SysDescr);
        if (m.Success)
        {
            s.OperatingSystem = $"VRP {m.Groups[1].Value}";
            s.FirmwareVersion = m.Groups[3].Value;
            if (string.IsNullOrEmpty(s.Model)) s.Model = m.Groups[2].Value;
        }
        else s.OperatingSystem = "VRP";
        var model = ModelLine.Match(s.SysDescr);
        if (model.Success && (string.IsNullOrEmpty(s.Model) || s.Model.Length < model.Groups[1].Value.Length)) s.Model = model.Groups[1].Value;
    }

    protected override async Task CollectHealthAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        await base.CollectHealthAsync(ctx, s, ct).ConfigureAwait(false);
        var t = ctx.Snmp;
        var cpu = (await t.TryColumnAsync(HwEntityCpuUsage, ct).ConfigureAwait(false)).Values.Select(v => v.AsLong() ?? 0).Where(v => v > 0).ToList();
        var mem = (await t.TryColumnAsync(HwEntityMemUsage, ct).ConfigureAwait(false)).Values.Select(v => v.AsLong() ?? 0).Where(v => v > 0).ToList();
        var tmp = (await t.TryColumnAsync(HwEntityTemperature, ct).ConfigureAwait(false)).Values.Select(v => v.AsLong() ?? 0).Where(v => v > 0 && v < 150).ToList();
        if (cpu.Count > 0) s.CpuPercent = cpu.Max();
        if (mem.Count > 0) s.MemoryPercent = mem.Max();
        if (tmp.Count > 0) s.TemperatureC = Math.Max(s.TemperatureC ?? 0, tmp.Max());
        if (cpu.Count > 0 || mem.Count > 0) s.ObservedCapabilities.Add(Capability.HealthMonitoring);
        else s.Limitations.Add("HUAWEI-ENTITY-EXTENT-MIB not available: CPU and memory reported as Not Available.");
        s.Limitations.Add("Fan and power-supply status for Huawei are read with 'display fan' / 'display power' in the command library (not polled over SNMP in this release).");
    }

    protected override bool IsManagementPort(Port p) => base.IsManagementPort(p) || p.Name.StartsWith("MEth", StringComparison.OrdinalIgnoreCase);

    protected override PortMediaType GuessMedia(Port p)
    {
        var l = p.Name.ToLowerInvariant();
        if (l.StartsWith("xgigabitethernet") || l.StartsWith("10ge")) return PortMediaType.SfpPlus;
        if (l.StartsWith("multigigabitethernet")) return PortMediaType.Rj45;
        return base.GuessMedia(p);
    }

    // ---------------------------------------------------------------- cable diagnostics (VCT)

    public override CableTestSupport GetCableTestSupport(Device device, Port port)
    {
        if (port.MediaType != PortMediaType.Rj45)
            return new CableTestSupport { Level = CapabilityLevel.NotSupported, Explanation = "Virtual cable test applies to copper (RJ45) electrical ports only. Use 'display transceiver verbose' for optical ports." };
        var fam = Detect(device.SysObjectId, device.SysDescr)?.Family;
        var steps = new[]
        {
            new CliStep("system-view"),
            new CliStep($"interface {port.Name}"),
            new CliStep("virtual-cable-test", ExpectPrompt: @"\[Y/N\]", Answer: "Y", WaitAfterMs: 6000),
            new CliStep("return"),
        };
        return fam == FamilyCe
            ? new CableTestSupport
            {
                Level = CapabilityLevel.NotYetVerified, Disruptive = true, Method = "Huawei virtual-cable-test", Steps = steps,
                Explanation = "virtual-cable-test on CloudEngine copper ports has not been verified on hardware in this release. Services on the interface are interrupted during the test.",
                ManualInstructions = GenericManualSteps,
            }
            : new CableTestSupport
            {
                Level = CapabilityLevel.FullySupported, Disruptive = true, Method = "Huawei virtual-cable-test (VCT)", Steps = steps,
                Explanation = "Runs the VRP virtual cable test from the interface view. The switch warns that services on the interface stop for a short time; NetEngineer Pro answers 'Y' only because you confirmed.",
            };
    }

    static readonly Regex PairLength = new(@"Pair\s*([A-D])\s*length\s*:\s*(\d+(?:\.\d+)?)\s*m", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex PairState = new(@"Pair\s*([A-D])\s*state\s*:\s*([\w\-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex PairTable = new(@"^\s*Pair\s*([A-D])\s+([A-Za-z\-]+)\s+(\d+(?:\.\d+)?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

    public override CableTestResult ParseCableTest(string raw, Device device, Port port)
    {
        var text = CliText.Clean(raw);
        var r = NewResult(device, port, text);
        var lengths = PairLength.Matches(text).ToDictionary(m => m.Groups[1].Value.ToUpperInvariant(), m => double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        foreach (Match m in PairState.Matches(text))
        {
            var pair = m.Groups[1].Value.ToUpperInvariant();
            if (r.Pairs.Any(p => p.Pair == pair)) continue;
            var st = Map(m.Groups[2].Value);
            double? len = lengths.TryGetValue(pair, out var l) ? l : null;
            r.Pairs.Add(new CablePair { Pair = pair, Status = st, LengthMeters = st == CablePairStatus.Normal ? len : null, FaultDistanceMeters = st is CablePairStatus.Open or CablePairStatus.Short or CablePairStatus.ImpedanceMismatch ? len : null });
        }
        if (r.Pairs.Count == 0)
            foreach (Match m in PairTable.Matches(text))
            {
                var st = Map(m.Groups[2].Value);
                var len = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                r.Pairs.Add(new CablePair { Pair = m.Groups[1].Value.ToUpperInvariant(), Status = st, LengthMeters = st == CablePairStatus.Normal ? len : null, FaultDistanceMeters = st != CablePairStatus.Normal ? len : null });
            }
        r.Pairs.Sort((a, b) => string.CompareOrdinal(a.Pair, b.Pair));
        r.Completed = r.Pairs.Count > 0 && r.Pairs.All(p => p.Status != CablePairStatus.Unknown);
        var normal = r.Pairs.Where(p => p.Status == CablePairStatus.Normal && p.LengthMeters != null).ToList();
        if (normal.Count > 0) r.CableLengthMeters = normal.Max(p => p.LengthMeters);
        if (r.Pairs.Count == 0)
            r.Error = text.Contains("Error", StringComparison.OrdinalIgnoreCase) ? FirstLine(text.Split('\n').First(l => l.Contains("Error", StringComparison.OrdinalIgnoreCase))) : "No virtual-cable-test result could be parsed from the switch output.";
        return r;
    }

    static CablePairStatus Map(string s) => s.Trim().ToLowerInvariant() switch
    {
        "ok" or "normal" => CablePairStatus.Normal,
        "open" => CablePairStatus.Open,
        "short" or "short-circuit" => CablePairStatus.Short,
        "crosstalk" => CablePairStatus.Crosstalk,
        var x when x.Contains("mismatch") || x.Contains("impedance") || x.Contains("ill") => CablePairStatus.ImpedanceMismatch,
        _ => CablePairStatus.Unknown,
    };

    // ---------------------------------------------------------------- port detail

    protected override IReadOnlyList<string> PortDetailCommands(Device device, Port port)
    {
        var list = new List<string> { "screen-length 0 temporary", $"display interface {port.Name}", $"display logbuffer | include {port.Name}" };
        if (port.MediaType is not (PortMediaType.Rj45 or PortMediaType.Management)) list.Add($"display transceiver interface {port.Name} verbose");
        return list;
    }

    public override PortCliDetail ParsePortDetail(IReadOnlyList<(string Command, string Output)> outputs, Port port)
    {
        var d = new PortCliDetail();
        foreach (var (cmd, text) in outputs)
        {
            if (cmd.StartsWith("display interface"))
            {
                var st = Regex.Match(text, @"current state\s*:\s*([^\n]+)", RegexOptions.IgnoreCase);
                if (st.Success)
                {
                    d.StatusText = st.Groups[1].Value.Trim();
                    var err = Regex.Match(d.StatusText, @"ERROR DOWN\s*\(([^)]+)\)", RegexOptions.IgnoreCase);
                    d.ErrDisabled = err.Success;
                    if (err.Success) d.ErrDisabledReason = err.Groups[1].Value;
                    if (err.Success && err.Groups[1].Value.Contains("port-security", StringComparison.OrdinalIgnoreCase)) d.PortSecurityViolation = true;
                }
            }
            else if (cmd.StartsWith("display logbuffer"))
            {
                foreach (var l in text.Split('\n').Where(l => l.Contains(port.Name, StringComparison.OrdinalIgnoreCase)).TakeLast(15)) d.RecentLogLines.Add(l.Trim());
            }
            else if (cmd.StartsWith("display transceiver"))
            {
                double? Field(string pattern) { var m = Regex.Match(text, pattern + @"\s*:\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase); return m.Success ? Num(m.Groups[1].Value) : null; }
                d.RxPowerDbm = Field(@"(?:Current\s+)?RX\s*Power\s*\(dBm\)");
                d.TxPowerDbm = Field(@"(?:Current\s+)?TX\s*Power\s*\(dBm\)");
                d.SfpTemperatureC = Field(@"Temperature\s*\([^)]*\)");
                d.SfpVoltage = Field(@"Voltage\s*\(V\)");
                d.SfpBiasMa = Field(@"Bias\s*Current\s*\(mA\)");
                d.RxLowAlarmDbm = Field(@"RX\s*Power\s*Low\s*(?:Threshold|Alarm)\s*\(dBm\)");
                d.RxLowWarnDbm = Field(@"RX\s*Power\s*Low\s*Warning\s*\(dBm\)");
                d.TxLowWarnDbm = Field(@"TX\s*Power\s*Low\s*Warning\s*\(dBm\)");
                d.TxHighWarnDbm = Field(@"TX\s*Power\s*High\s*Warning\s*\(dBm\)");
                d.WavelengthNm = Field(@"Wavelength\s*\(nm\)");
                var ty = Regex.Match(text, @"Transceiver Type\s*:\s*([^\n]+)", RegexOptions.IgnoreCase);
                if (ty.Success) d.SfpType = ty.Groups[1].Value.Trim();
                var vn = Regex.Match(text, @"Vendor Name\s*:\s*([^\n]+)", RegexOptions.IgnoreCase);
                if (vn.Success) d.SfpVendor = vn.Groups[1].Value.Trim();
                var pn = Regex.Match(text, @"Vendor Part Number\s*:\s*([^\n]+)", RegexOptions.IgnoreCase);
                if (pn.Success) d.SfpPartNumber = pn.Groups[1].Value.Trim();
                var sn = Regex.Match(text, @"(?:Vendor )?Serial Number\s*:\s*([^\n]+)", RegexOptions.IgnoreCase);
                if (sn.Success) d.SfpSerial = sn.Groups[1].Value.Trim();
            }
        }
        return d;
    }

    // ---------------------------------------------------------------- command library & changes

    public override IReadOnlyList<LibraryCommand> CommandLibrary(Device device) => new List<LibraryCommand>
    {
        new(CommandCategory.InterfaceInformation, "Interface summary", "display interface brief"),
        new(CommandCategory.InterfaceInformation, "Interface details and counters", "display interface {if}", NeedsInterface: true),
        new(CommandCategory.VlanInformation, "VLAN summary", "display vlan"),
        new(CommandCategory.VlanInformation, "Port VLAN membership", "display port vlan"),
        new(CommandCategory.MacAddressTables, "MAC address table", "display mac-address"),
        new(CommandCategory.MacAddressTables, "MAC addresses on interface", "display mac-address | include {if}", NeedsInterface: true),
        new(CommandCategory.ArpTables, "ARP table", "display arp"),
        new(CommandCategory.NeighborDiscovery, "LLDP neighbors", "display lldp neighbor brief"),
        new(CommandCategory.NeighborDiscovery, "LLDP neighbor on interface", "display lldp neighbor interface {if}", NeedsInterface: true),
        new(CommandCategory.SystemHealth, "Software version", "display version"),
        new(CommandCategory.SystemHealth, "Device and boards", "display device"),
        new(CommandCategory.SystemHealth, "Serial numbers", "display esn"),
        new(CommandCategory.SystemHealth, "CPU usage", "display cpu-usage"),
        new(CommandCategory.SystemHealth, "Memory usage", "display memory-usage"),
        new(CommandCategory.SystemHealth, "Fans", "display fan"),
        new(CommandCategory.SystemHealth, "Power supplies", "display power"),
        new(CommandCategory.SystemHealth, "Temperature", "display temperature all", DocumentationVerified: false),
        new(CommandCategory.SystemHealth, "Log buffer", "display logbuffer"),
        new(CommandCategory.SpanningTree, "STP summary", "display stp brief"),
        new(CommandCategory.LinkAggregation, "Eth-Trunk status", "display eth-trunk"),
        new(CommandCategory.PoeDiagnostics, "PoE power", "display poe power", DocumentationVerified: false),
        new(CommandCategory.OpticalDiagnostics, "Transceivers (all)", "display transceiver verbose"),
        new(CommandCategory.OpticalDiagnostics, "Transceiver on interface", "display transceiver interface {if} verbose", NeedsInterface: true),
        new(CommandCategory.CableDiagnostics, "Virtual cable test (interrupts the link, run from interface view)", "virtual-cable-test", ReadOnly: false, Note: "Run inside 'interface {if}' in system-view; answers Y to the confirmation."),
        new(CommandCategory.ConfigurationBackup, "Current configuration", "display current-configuration"),
        new(CommandCategory.ConfigurationBackup, "Saved configuration", "display saved-configuration"),
    };

    static ChangePlan Plan(Device d, Port p, string title, string[] body, string[] rollback, bool disruptive, string impact, CapabilityLevel level = CapabilityLevel.FullySupported) => new()
    {
        Title = title, Device = d.ToString(), Interface = p.Name, Disruptive = disruptive, ServiceImpact = impact, Verification = level,
        Steps = new[] { new CliStep("system-view"), new CliStep($"interface {p.Name}") }.Concat(body.Select(b => new CliStep(b))).Append(new CliStep("return")).ToList(),
        RollbackSteps = new[] { new CliStep("system-view"), new CliStep($"interface {p.Name}") }.Concat(rollback.Select(b => new CliStep(b))).Append(new CliStep("return")).ToList(),
        VerifySteps = new[] { new CliStep($"display interface {p.Name}") },
    };

    public override ChangePlan? PlanPortAdminState(Device device, Port port, bool enable) =>
        Plan(device, port, enable ? "Enable port" : "Disable port", new[] { enable ? "undo shutdown" : "shutdown" }, new[] { enable ? "shutdown" : "undo shutdown" }, !enable,
             enable ? "The port will come up and the connected endpoint regains connectivity." : "The connected endpoint loses connectivity until the port is re-enabled.");

    public override ChangePlan? PlanPortDescription(Device device, Port port, string description)
    {
        var desc = SafeDescription(description); var old = SafeDescription(port.Alias);
        return Plan(device, port, "Edit port description", new[] { desc.Length == 0 ? "undo description" : $"description {desc}" }, new[] { old.Length == 0 ? "undo description" : $"description {old}" }, false, "No traffic impact.");
    }

    public override ChangePlan? PlanPoeRestart(Device device, Port port) =>
        Plan(device, port, "Restart PoE", new[] { "undo poe enable", "poe enable" }, new[] { "poe enable" }, true, "The powered device loses power and reboots.", CapabilityLevel.PartiallySupported);

    public override IReadOnlyList<CliStep>? ConfigBackupSteps(Device device) => new[] { new CliStep("screen-length 0 temporary"), new CliStep("display current-configuration") };

    // ---------------------------------------------------------------- compatibility database

    static readonly string[] Refs =
    {
        "Huawei S Series Switch Command Reference: virtual-cable-test, display transceiver, display interface",
        "HUAWEI-ENTITY-EXTENT-MIB (hwEntityCpuUsage, hwEntityMemUsage, hwEntityTemperature)",
        "RFC 2863 IF-MIB, RFC 4188 BRIDGE-MIB, RFC 4363 Q-BRIDGE-MIB, IEEE 802.1AB LLDP-MIB",
    };

    public override IEnumerable<CompatibilityEntry> Compatibility => new[]
    {
        Entry(FamilyS, "", "S1720/S2700/S5700/S5720/S5735/S6730 and other VRP campus switches",
              (Capability.Tdr, CapabilityLevel.FullySupported), (Capability.CableDiagnostics, CapabilityLevel.FullySupported), (Capability.CableFaultDistance, CapabilityLevel.FullySupported), (Capability.PoeManagement, CapabilityLevel.PartiallySupported)),
        Entry(FamilyS, "^S1720", "S1720 web-managed models have limited CLI",
              (Capability.Tdr, CapabilityLevel.NotYetVerified), (Capability.CableDiagnostics, CapabilityLevel.NotYetVerified), (Capability.CableFaultDistance, CapabilityLevel.NotYetVerified), (Capability.Ssh, CapabilityLevel.PartiallySupported)),
        Entry(FamilyCe, "", "CloudEngine data-center switches; copper VCT not verified",
              (Capability.Tdr, CapabilityLevel.NotYetVerified), (Capability.CableDiagnostics, CapabilityLevel.NotYetVerified), (Capability.CableFaultDistance, CapabilityLevel.NotYetVerified), (Capability.PoeMonitoring, CapabilityLevel.NotSupported), (Capability.PoeManagement, CapabilityLevel.NotSupported), (Capability.RestApi, CapabilityLevel.NotYetVerified)),
    };

    CompatibilityEntry Entry(string family, string model, string notes, params (Capability, CapabilityLevel)[] specific)
    {
        var caps = new Dictionary<Capability, CapabilityLevel>
        {
            [Capability.SnmpV1] = CapabilityLevel.FullySupported, [Capability.SnmpV2c] = CapabilityLevel.FullySupported, [Capability.SnmpV3] = CapabilityLevel.FullySupported,
            [Capability.Ssh] = CapabilityLevel.FullySupported, [Capability.RestApi] = CapabilityLevel.NotSupported, [Capability.Cdp] = CapabilityLevel.NotSupported,
            [Capability.InterfaceMonitoring] = CapabilityLevel.FullySupported, [Capability.HealthMonitoring] = CapabilityLevel.FullySupported,
            [Capability.VlanMonitoring] = CapabilityLevel.FullySupported, [Capability.MacTable] = CapabilityLevel.FullySupported, [Capability.Lldp] = CapabilityLevel.FullySupported,
            [Capability.PoeMonitoring] = CapabilityLevel.PartiallySupported, [Capability.OpticalDiagnostics] = CapabilityLevel.PartiallySupported,
            [Capability.ConfigBackup] = CapabilityLevel.FullySupported, [Capability.ConfigRestore] = CapabilityLevel.NotYetVerified,
            [Capability.ConfigManagement] = CapabilityLevel.PartiallySupported, [Capability.FlowTelemetry] = CapabilityLevel.NotYetVerified,
        };
        foreach (var (c, l) in specific) caps[c] = l;
        return new CompatibilityEntry { Vendor = Vendor.Huawei, Family = family, ModelPattern = model, Capabilities = caps, Notes = notes, References = Refs };
    }
}
