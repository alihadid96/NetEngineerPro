using System.Globalization;
using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Vendors.Netgear;

/// <summary>
/// NETGEAR Fully Managed (M4250/M4300/M4350, GSM), M4500, Smart Managed (GS1xxT/GS3xxTP/GS7xxT) and Plus switches.
/// References: docs/vendor-reference.md#netgear.
/// </summary>
public sealed class NetgearAdapter : VendorAdapterBase
{
    public const string EnterprisePrefix = "1.3.6.1.4.1.4526.";
    public const string FamilyFully = "Fully Managed";
    public const string FamilyM4500 = "M4500";
    public const string FamilySmart = "Smart Managed";
    public const string FamilyPlus = "Plus";

    public override Vendor Vendor => Vendor.Netgear;
    public override string Name => "NetgearAdapter";

    static readonly Regex ModelRx = new(@"\b((?:M4250|M4300|M4350|M4500|GSM|XSM|GS|XS|MS)[\w\-]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public override VendorMatch? Detect(string sysObjectId, string sysDescr)
    {
        var oid = sysObjectId.TrimStart('.');
        var d = sysDescr ?? "";
        var isNg = oid.StartsWith(EnterprisePrefix, StringComparison.Ordinal) || d.Contains("NETGEAR", StringComparison.OrdinalIgnoreCase) || d.Contains("ProSAFE", StringComparison.OrdinalIgnoreCase)
                   || Regex.IsMatch(d, @"^\s*(M4250|M4300|M4350|M4500|GSM\d)", RegexOptions.IgnoreCase);
        if (!isNg) return null;
        var model = ModelRx.Match(d).Value.ToUpperInvariant();
        return new(Vendor.Netgear, FamilyOf(model), string.IsNullOrEmpty(model) ? "NETGEAR enterprise OID (4526)" : $"model {model}");
    }

    public static string FamilyOf(string model)
    {
        if (model.StartsWith("M4500")) return FamilyM4500;
        if (model.StartsWith("M4250") || model.StartsWith("M4300") || model.StartsWith("M4350") || model.StartsWith("GSM") || model.StartsWith("XSM")) return FamilyFully;
        if (Regex.IsMatch(model, @"^(GS|XS|MS)\d+\w*E(P|PP)?(-|$|v)")) return FamilyPlus;            // GS308E, GS316EP, XS508M is unmanaged (not matched)
        if (Regex.IsMatch(model, @"^(GS|XS|MS)\d+\w*T")) return FamilySmart;                          // GS110TP, GS724TP, XS512EM? (smart), MS510TX
        return FamilySmart;
    }

    protected override void ParseIdentity(DeviceSnapshot s)
    {
        var m = ModelRx.Match(s.SysDescr);
        if (m.Success && string.IsNullOrEmpty(s.Model)) s.Model = m.Groups[1].Value;
        s.OperatingSystem = s.Family switch { FamilyFully => "NETGEAR Fully Managed OS", FamilyM4500 => "NETGEAR M4500 OS", FamilySmart => "NETGEAR Smart Managed firmware", _ => "NETGEAR firmware" };
        if (string.IsNullOrEmpty(s.FirmwareVersion))
        {
            var v = Regex.Match(s.SysDescr, @"\b(\d+\.\d+\.\d+\.\d+)\b");
            if (v.Success) s.FirmwareVersion = v.Groups[1].Value;
        }
    }

    protected override async Task CollectHealthAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        await base.CollectHealthAsync(ctx, s, ct).ConfigureAwait(false);
        s.Limitations.Add("NETGEAR CPU/memory OIDs (FASTPATH private MIBs) are not polled in this release; temperature comes from ENTITY-SENSOR-MIB where available. Use 'show process cpu' from the command library.");
    }

    protected override void ClassifyPort(Port p)
    {
        base.ClassifyPort(p);
        // NETGEAR: unit/slot/port (1/0/24); LAGs are 0/3/x or "lag x"; VLAN routing interfaces 0/4/x.
        var m = Regex.Match(p.Name, @"^(\d+)/(\d+)/(\d+)$");
        if (m.Success)
        {
            var unit = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var slot = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            p.Unit = Math.Max(1, unit);
            if (unit == 0 && slot >= 3) p.IsPhysical = false;
        }
        if (p.Name.StartsWith("lag", StringComparison.OrdinalIgnoreCase) || p.Name.StartsWith("ch", StringComparison.OrdinalIgnoreCase)) p.IsPhysical = false;
    }

    // ---------------------------------------------------------------- cable diagnostics

    public override CableTestSupport GetCableTestSupport(Device device, Port port)
    {
        var fam = Detect(device.SysObjectId, device.SysDescr)?.Family;
        if (port.MediaType != PortMediaType.Rj45)
            return new CableTestSupport { Level = CapabilityLevel.NotSupported, Explanation = "Cable diagnostics apply to copper (RJ45) ports only." };
        return fam switch
        {
            FamilyFully => new CableTestSupport
            {
                Level = CapabilityLevel.NotYetVerified, Disruptive = true, Method = "NETGEAR cablestatus",
                Explanation = "Uses the privileged-EXEC 'cablestatus' command of the Fully Managed CLI. Output format not yet verified on hardware in this release; the link may be interrupted while the test runs.",
                Steps = new[] { new CliStep($"cablestatus {port.Name}", WaitAfterMs: 4000) },
                ManualInstructions = GenericManualSteps,
            },
            FamilySmart => new CableTestSupport { Level = CapabilityLevel.NotSupported, Explanation = "Smart Managed switches run the cable test from the web interface (System > Monitoring > Cable Tester or equivalent); there is no remote CLI.", ManualInstructions = GenericManualSteps },
            FamilyPlus => new CableTestSupport { Level = CapabilityLevel.NotSupported, Explanation = "Plus switches are managed through the NETGEAR utility/web UI only.", ManualInstructions = GenericManualSteps },
            _ => new CableTestSupport { Level = CapabilityLevel.NotYetVerified, Explanation = "Cable diagnostics on M4500 have not been verified for this release.", ManualInstructions = GenericManualSteps },
        };
    }

    static readonly Regex Kv = new(@"^\s*([A-Za-z][A-Za-z \-/]+?)\s*\.{2,}\s*(.+?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);

    public override CableTestResult ParseCableTest(string raw, Device device, Port port)
    {
        var text = CliText.Clean(raw);
        var r = NewResult(device, port, text);
        var kv = Kv.Matches(text).GroupBy(m => m.Groups[1].Value.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Last().Groups[2].Value.Trim());
        if (!kv.TryGetValue("cable status", out var status)) { r.Error = "No cablestatus result could be parsed from the switch output."; return r; }
        var st = status.ToLowerInvariant() switch
        {
            var s when s.StartsWith("normal") => CablePairStatus.Normal,
            var s when s.Contains("open") && s.Contains("short") => CablePairStatus.Short,
            var s when s.StartsWith("open") || s.Contains("not connected") => CablePairStatus.Open,
            var s when s.StartsWith("short") => CablePairStatus.Short,
            var s when s.Contains("crosstalk") => CablePairStatus.Crosstalk,
            var s when s.Contains("fail") || s.Contains("untested") => CablePairStatus.NotCompleted,
            _ => CablePairStatus.Unknown,
        };
        double? len = null;
        if (kv.TryGetValue("cable length", out var lenText))
        {
            var range = Regex.Match(lenText, @"(\d+)\s*-\s*(\d+)\s*m");
            var single = Regex.Match(lenText, @"(\d+)\s*m");
            if (range.Success) len = (double.Parse(range.Groups[1].Value) + double.Parse(range.Groups[2].Value)) / 2;
            else if (single.Success) len = double.Parse(single.Groups[1].Value);
        }
        double? fault = null;
        foreach (var key in new[] { "failure location", "fault distance" })
            if (kv.TryGetValue(key, out var f) && Regex.Match(f, @"(\d+(?:\.\d+)?)") is { Success: true } fm) fault = double.Parse(fm.Groups[1].Value, CultureInfo.InvariantCulture);
        r.Pairs.Add(new CablePair { Pair = "All", Status = st, LengthMeters = st == CablePairStatus.Normal ? len : null, FaultDistanceMeters = st != CablePairStatus.Normal ? fault : null });
        r.CableLengthMeters = st == CablePairStatus.Normal ? len : null;
        r.Completed = st is not (CablePairStatus.Unknown or CablePairStatus.NotCompleted);
        return r;
    }

    public override IReadOnlyList<CliStep> WithSessionPreamble(AdapterContext ctx, IReadOnlyList<CliStep> steps) =>
        Detect(ctx.Device.SysObjectId, ctx.Device.SysDescr)?.Family is FamilyFully or FamilyM4500
            ? new[] { new CliStep("enable", ExpectPrompt: "Password:", Answer: ctx.EnablePassword ?? ""), new CliStep("terminal length 0") }.Concat(steps).ToList()
            : steps;

    // ---------------------------------------------------------------- port detail

    protected override IReadOnlyList<string> PortDetailCommands(Device device, Port port) =>
        Detect(device.SysObjectId, device.SysDescr)?.Family is FamilyFully or FamilyM4500
            ? new[] { $"show port {port.Name}", $"show logging buffered" }
            : Array.Empty<string>();

    public override PortCliDetail ParsePortDetail(IReadOnlyList<(string Command, string Output)> outputs, Port port)
    {
        var d = new PortCliDetail();
        foreach (var (cmd, text) in outputs)
        {
            if (cmd.StartsWith("show port"))
            {
                var row = text.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith(port.Name + " ", StringComparison.Ordinal));
                if (row != null)
                {
                    d.StatusText = row.Trim();
                    if (row.Contains("D-Disable", StringComparison.OrdinalIgnoreCase) || row.Contains("Diag", StringComparison.OrdinalIgnoreCase)) { d.ErrDisabled = true; d.ErrDisabledReason = "diagnostically disabled"; }
                    else d.ErrDisabled = false;
                }
            }
            else if (cmd.StartsWith("show logging"))
                foreach (var l in text.Split('\n').Where(l => l.Contains(port.Name, StringComparison.Ordinal)).TakeLast(15)) d.RecentLogLines.Add(l.Trim());
        }
        return d;
    }

    // ---------------------------------------------------------------- command library & changes

    public override IReadOnlyList<LibraryCommand> CommandLibrary(Device device)
    {
        if (Detect(device.SysObjectId, device.SysDescr)?.Family is not (FamilyFully or FamilyM4500)) return Array.Empty<LibraryCommand>();
        return new List<LibraryCommand>
        {
            new(CommandCategory.InterfaceInformation, "All ports", "show port all"),
            new(CommandCategory.InterfaceInformation, "Port status", "show port {if}", NeedsInterface: true),
            new(CommandCategory.InterfaceInformation, "Port counters", "show interface ethernet {if}", NeedsInterface: true, DocumentationVerified: false),
            new(CommandCategory.VlanInformation, "VLANs", "show vlan brief"),
            new(CommandCategory.VlanInformation, "Port VLAN membership", "show vlan port all", DocumentationVerified: false),
            new(CommandCategory.MacAddressTables, "MAC address table", "show mac-addr-table"),
            new(CommandCategory.ArpTables, "ARP table", "show arp"),
            new(CommandCategory.NeighborDiscovery, "LLDP neighbors", "show lldp remote-device all"),
            new(CommandCategory.SystemHealth, "Version / hardware", "show version"),
            new(CommandCategory.SystemHealth, "CPU", "show process cpu", DocumentationVerified: false),
            new(CommandCategory.SystemHealth, "Environment", "show environment", DocumentationVerified: false),
            new(CommandCategory.SystemHealth, "Log", "show logging buffered"),
            new(CommandCategory.SpanningTree, "Spanning tree", "show spanning-tree"),
            new(CommandCategory.LinkAggregation, "LAGs", "show port-channel brief"),
            new(CommandCategory.PoeDiagnostics, "PoE", "show poe port all", DocumentationVerified: false),
            new(CommandCategory.OpticalDiagnostics, "Fiber optics", "show fiber-ports optics all", DocumentationVerified: false),
            new(CommandCategory.CableDiagnostics, "Cable status (may interrupt the link)", "cablestatus {if}", ReadOnly: false, NeedsInterface: true, DocumentationVerified: false),
            new(CommandCategory.ConfigurationBackup, "Running configuration", "show running-config"),
        };
    }

    ChangePlan? Plan(Device d, Port p, string title, string[] body, string[] rollback, bool disruptive, string impact, CapabilityLevel level)
    {
        if (Detect(d.SysObjectId, d.SysDescr)?.Family is not (FamilyFully or FamilyM4500)) return null;
        var pre = new[] { new CliStep("configure"), new CliStep($"interface {p.Name}") };
        var post = new[] { new CliStep("exit"), new CliStep("exit") };
        return new ChangePlan
        {
            Title = title, Device = d.ToString(), Interface = p.Name, Disruptive = disruptive, ServiceImpact = impact, Verification = level,
            Steps = pre.Concat(body.Select(b => new CliStep(b))).Concat(post).ToList(),
            RollbackSteps = pre.Concat(rollback.Select(b => new CliStep(b))).Concat(post).ToList(),
            VerifySteps = new[] { new CliStep($"show port {p.Name}") },
        };
    }

    public override ChangePlan? PlanPortAdminState(Device device, Port port, bool enable) =>
        Plan(device, port, enable ? "Enable port" : "Disable port", new[] { enable ? "no shutdown" : "shutdown" }, new[] { enable ? "shutdown" : "no shutdown" }, !enable,
             enable ? "The port will come up." : "The connected endpoint loses connectivity until the port is re-enabled.", CapabilityLevel.PartiallySupported);

    public override ChangePlan? PlanPortDescription(Device device, Port port, string description)
    {
        var desc = SafeDescription(description); var old = SafeDescription(port.Alias);
        return Plan(device, port, "Edit port description", new[] { desc.Length == 0 ? "no description" : $"description \"{desc}\"" }, new[] { old.Length == 0 ? "no description" : $"description \"{old}\"" }, false, "No traffic impact.", CapabilityLevel.PartiallySupported);
    }

    public override ChangePlan? PlanPoeRestart(Device device, Port port) =>
        Plan(device, port, "Restart PoE", new[] { "no poe", "poe" }, new[] { "poe" }, true, "The powered device loses power and reboots.", CapabilityLevel.NotYetVerified);

    public override IReadOnlyList<CliStep>? ConfigBackupSteps(Device device) =>
        Detect(device.SysObjectId, device.SysDescr)?.Family is FamilyFully or FamilyM4500 ? new[] { new CliStep("terminal length 0"), new CliStep("show running-config") } : null;

    // ---------------------------------------------------------------- compatibility database

    static readonly string[] Refs =
    {
        "NETGEAR M4250/M4300/M4350 CLI Command Reference Manual (cablestatus, show port, show running-config)",
        "NETGEAR Smart Managed Pro / Plus user manuals (web-only cable tester)",
        "RFC 2863 IF-MIB, RFC 4188 BRIDGE-MIB, RFC 4363 Q-BRIDGE-MIB, RFC 3621 POWER-ETHERNET-MIB, IEEE 802.1AB LLDP-MIB",
    };

    public override IEnumerable<CompatibilityEntry> Compatibility => new[]
    {
        Entry(FamilyFully, "^M4250", "M4250 AV Line", (Capability.CableDiagnostics, CapabilityLevel.NotYetVerified)),
        Entry(FamilyFully, "^M4300", "M4300 series", (Capability.CableDiagnostics, CapabilityLevel.NotYetVerified)),
        Entry(FamilyFully, "^M4350", "M4350 series", (Capability.CableDiagnostics, CapabilityLevel.NotYetVerified)),
        Entry(FamilyFully, "", "GSM/XSM Fully Managed", (Capability.CableDiagnostics, CapabilityLevel.NotYetVerified)),
        Entry(FamilyM4500, "", "M4500 data-center series (different OS); CLI features not yet verified",
              (Capability.CableDiagnostics, CapabilityLevel.NotYetVerified), (Capability.PoeMonitoring, CapabilityLevel.NotSupported), (Capability.PoeManagement, CapabilityLevel.NotSupported), (Capability.ConfigBackup, CapabilityLevel.NotYetVerified)),
        new CompatibilityEntry
        {
            Vendor = Vendor.Netgear, Family = FamilySmart, References = Refs, Notes = "Smart Managed (GS1xxT/GS3xxTP/GS7xxT/MS510TX): web UI managed; SNMP monitoring only.",
            Capabilities = new()
            {
                [Capability.SnmpV1] = CapabilityLevel.PartiallySupported, [Capability.SnmpV2c] = CapabilityLevel.FullySupported, [Capability.SnmpV3] = CapabilityLevel.NotYetVerified,
                [Capability.Ssh] = CapabilityLevel.NotSupported, [Capability.InterfaceMonitoring] = CapabilityLevel.FullySupported, [Capability.VlanMonitoring] = CapabilityLevel.PartiallySupported,
                [Capability.MacTable] = CapabilityLevel.PartiallySupported, [Capability.Lldp] = CapabilityLevel.PartiallySupported, [Capability.Cdp] = CapabilityLevel.NotSupported,
                [Capability.CableDiagnostics] = CapabilityLevel.NotSupported, [Capability.Tdr] = CapabilityLevel.NotSupported, [Capability.CableFaultDistance] = CapabilityLevel.NotSupported,
                [Capability.PoeMonitoring] = CapabilityLevel.PartiallySupported, [Capability.PoeManagement] = CapabilityLevel.NotSupported,
                [Capability.ConfigBackup] = CapabilityLevel.NotSupported, [Capability.ConfigRestore] = CapabilityLevel.NotSupported, [Capability.ConfigManagement] = CapabilityLevel.NotSupported,
            },
        },
        new CompatibilityEntry
        {
            Vendor = Vendor.Netgear, Family = FamilyPlus, References = Refs, Notes = "Plus switches (GS105E/GS108E/GS308E/GS316EP...): no SNMP/SSH on most models; inventory/documentation only.",
            Capabilities = Enum.GetValues<Capability>().ToDictionary(c => c, c => CapabilityLevel.NotSupported),
        },
    };

    static CompatibilityEntry Entry(string family, string model, string notes, params (Capability, CapabilityLevel)[] specific)
    {
        var caps = new Dictionary<Capability, CapabilityLevel>
        {
            [Capability.SnmpV1] = CapabilityLevel.FullySupported, [Capability.SnmpV2c] = CapabilityLevel.FullySupported, [Capability.SnmpV3] = CapabilityLevel.FullySupported,
            [Capability.Ssh] = CapabilityLevel.FullySupported, [Capability.RestApi] = CapabilityLevel.NotYetVerified, [Capability.Cdp] = CapabilityLevel.NotSupported,
            [Capability.InterfaceMonitoring] = CapabilityLevel.FullySupported, [Capability.HealthMonitoring] = CapabilityLevel.PartiallySupported,
            [Capability.VlanMonitoring] = CapabilityLevel.FullySupported, [Capability.MacTable] = CapabilityLevel.FullySupported, [Capability.Lldp] = CapabilityLevel.FullySupported,
            [Capability.Tdr] = CapabilityLevel.NotYetVerified, [Capability.CableFaultDistance] = CapabilityLevel.NotYetVerified,
            [Capability.PoeMonitoring] = CapabilityLevel.PartiallySupported, [Capability.PoeManagement] = CapabilityLevel.NotYetVerified, [Capability.OpticalDiagnostics] = CapabilityLevel.NotYetVerified,
            [Capability.ConfigBackup] = CapabilityLevel.PartiallySupported, [Capability.ConfigRestore] = CapabilityLevel.NotYetVerified, [Capability.ConfigManagement] = CapabilityLevel.PartiallySupported,
            [Capability.FlowTelemetry] = CapabilityLevel.NotYetVerified,
        };
        foreach (var (c, l) in specific) caps[c] = l;
        return new CompatibilityEntry { Vendor = Vendor.Netgear, Family = family, ModelPattern = model, Capabilities = caps, Notes = notes, References = Refs };
    }
}
