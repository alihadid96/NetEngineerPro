using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;
using NetEngineerPro.Core.Vendors;

namespace NetEngineerPro.Vendors.Aruba;

/// <summary>
/// HPE Aruba Networking switches: AOS-CX (CX 4100i/6000/6100/6200/6300/6400/8xxx), ArubaOS-Switch / legacy ProCurve
/// (2530/2540/2930F/2930M/3810/5400R) and Aruba Instant On (SNMP only). References: docs/vendor-reference.md#aruba.
/// </summary>
public sealed class ArubaAdapter : VendorAdapterBase
{
    public const string CxPrefix = "1.3.6.1.4.1.47196.";
    public const string HpSwitchPrefix = "1.3.6.1.4.1.11.2.3.7.11.";
    public const string FamilyCx = "AOS-CX";
    public const string FamilyAos = "ArubaOS-Switch";
    public const string FamilyInstantOn = "Instant On";

    // HP-SWITCH... hpSwitchCpuStat (ArubaOS-Switch / ProCurve). Not yet verified on hardware in this release.
    public const string HpSwitchCpuStat = "1.3.6.1.4.1.11.2.14.11.5.1.9.6.1.0";

    public override Vendor Vendor => Vendor.Aruba;
    public override string Name => "ArubaAdapter";

    public override VendorMatch? Detect(string sysObjectId, string sysDescr)
    {
        var oid = sysObjectId.TrimStart('.');
        var d = sysDescr ?? "";
        if (d.Contains("Instant On", StringComparison.OrdinalIgnoreCase)) return new(Vendor.Aruba, FamilyInstantOn, "Instant On in sysDescr");
        if (oid.StartsWith(CxPrefix, StringComparison.Ordinal) || d.Contains("ArubaOS-CX", StringComparison.OrdinalIgnoreCase) || d.Contains("AOS-CX", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(d, @"\b[A-Z]{2}\.\d{2}\.\d{2}\.\d{4}\b") && d.Contains("Aruba", StringComparison.OrdinalIgnoreCase) && !d.Contains("revision", StringComparison.OrdinalIgnoreCase))
            return new(Vendor.Aruba, FamilyCx, "AOS-CX");
        if (oid.StartsWith(HpSwitchPrefix, StringComparison.Ordinal) && (d.Contains("Switch", StringComparison.OrdinalIgnoreCase) || d.Contains("ProCurve", StringComparison.OrdinalIgnoreCase))
            || d.Contains("ProCurve", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(d, @"^(Aruba|HP|HPE)\s+J[0-9A-Z]{5}.*revision", RegexOptions.IgnoreCase))
            return new(Vendor.Aruba, FamilyAos, "ArubaOS-Switch / ProCurve");
        return null;
    }

    static readonly Regex CxFirmware = new(@"\b([A-Z]{2}\.\d{2}\.\d{2}\.\d{4})\b", RegexOptions.Compiled);
    static readonly Regex AosLine = new(@"^(?:Aruba|HP|HPE|ProCurve)\s+(?:Networking\s+)?(J[0-9A-Z]{5})\s+(.+?)\s*(?:Switch)?\s*,\s*revision\s+([\w\.]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex CxLine = new(@"^(?:Aruba|HPE Aruba Networking)\s+(\w{5,6})\s+(.+?)\s+[A-Z]{2}\.\d{2}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    protected override void ParseIdentity(DeviceSnapshot s)
    {
        if (s.Family == FamilyCx)
        {
            s.OperatingSystem = "AOS-CX";
            var fw = CxFirmware.Match(s.SysDescr);
            if (fw.Success) s.FirmwareVersion = fw.Groups[1].Value;
            var m = CxLine.Match(s.SysDescr);
            if (m.Success && (string.IsNullOrEmpty(s.Model) || IsProductNumber(s.Model))) s.Model = $"{m.Groups[2].Value.Trim()} ({m.Groups[1].Value})";
        }
        else if (s.Family == FamilyAos)
        {
            s.OperatingSystem = "ArubaOS-Switch";
            var m = AosLine.Match(s.SysDescr);
            if (m.Success)
            {
                s.FirmwareVersion = m.Groups[3].Value;
                if (string.IsNullOrEmpty(s.Model) || IsProductNumber(s.Model)) s.Model = $"{m.Groups[2].Value.Trim()} ({m.Groups[1].Value})";
            }
        }
        else s.OperatingSystem = "Instant On";
    }

    /// <summary>HPE product numbers such as JL659A / J9772A — replaced by the descriptive model from sysDescr.</summary>
    static bool IsProductNumber(string model) => Regex.IsMatch(model.Trim(), @"^J[L\d][\dA-Z]{3,4}$");

    protected override async Task CollectHealthAsync(AdapterContext ctx, DeviceSnapshot s, CancellationToken ct)
    {
        await base.CollectHealthAsync(ctx, s, ct).ConfigureAwait(false);
        if (s.Family == FamilyAos)
        {
            var cpu = await ctx.Snmp.TryGetAsync(HpSwitchCpuStat, ct).ConfigureAwait(false);
            if (cpu.Exists && cpu.AsLong() is { } c and >= 0 and <= 100) { s.CpuPercent = c; s.ObservedCapabilities.Add(Capability.HealthMonitoring); }
        }
        if (s.CpuPercent == null) s.Limitations.Add("CPU/memory for this Aruba family are not polled over SNMP in this release (shown as Not Available); use 'show system resource-utilization' / 'show cpu' from the command library.");
    }

    protected override bool IsManagementPort(Port p) => base.IsManagementPort(p) || p.Name.Equals("mgmt", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("OOBM", StringComparison.OrdinalIgnoreCase);

    protected override void ClassifyPort(Port p)
    {
        base.ClassifyPort(p);
        // ArubaOS-Switch modular names: A1..A24, B1.. — module letter maps to a separate panel row.
        var mod = Regex.Match(p.Name, @"^([A-L])(\d+)$");
        if (mod.Success) { p.Unit = mod.Groups[1].Value[0] - 'A' + 1; p.PortNumber = int.Parse(mod.Groups[2].Value); }
        // AOS-CX: member/slot/port e.g. 1/1/49
        var cx = Regex.Match(p.Name, @"^(\d+)/(\d+)/(\d+)$");
        if (cx.Success) { p.Unit = int.Parse(cx.Groups[1].Value); p.PortNumber = int.Parse(cx.Groups[3].Value); }
        if (p.Name.StartsWith("Trk", StringComparison.OrdinalIgnoreCase) || p.Name.StartsWith("lag", StringComparison.OrdinalIgnoreCase)) p.IsPhysical = false;
    }

    // ---------------------------------------------------------------- cable diagnostics

    public override CableTestSupport GetCableTestSupport(Device device, Port port)
    {
        var fam = Detect(device.SysObjectId, device.SysDescr)?.Family;
        if (port.MediaType != PortMediaType.Rj45)
            return new CableTestSupport { Level = CapabilityLevel.NotSupported, Explanation = "Cable diagnostics apply to copper (RJ45) ports only." };
        return new CableTestSupport
        {
            Level = fam == FamilyInstantOn ? CapabilityLevel.NotSupported : CapabilityLevel.NotYetVerified,
            Explanation = fam == FamilyInstantOn
                ? "Instant On switches expose cable diagnostics only in the Instant On web/mobile portal; no remote CLI is available."
                : $"Remote cable diagnostics for {fam} are documented by HPE Aruba Networking but the command syntax and output have not been verified against hardware in this release, so NetEngineer Pro does not run them automatically. Use the switch's cable diagnostic from its CLI or web UI and follow the manual procedure below.",
            ManualInstructions = GenericManualSteps,
        };
    }

    public override CableTestResult ParseCableTest(string raw, Device device, Port port)
    {
        var r = NewResult(device, port, CliText.Clean(raw));
        r.Error = "Aruba cable-test output parsing is not yet verified; raw output is kept for the engineer.";
        return r;
    }

    // ---------------------------------------------------------------- port detail

    protected override IReadOnlyList<string> PortDetailCommands(Device device, Port port)
    {
        var fam = Detect(device.SysObjectId, device.SysDescr)?.Family;
        return fam switch
        {
            FamilyCx => new[] { "no page", $"show interface {port.Name}" },
            FamilyAos => new[] { "no page", $"show interfaces {port.Name}" },
            _ => Array.Empty<string>(),
        };
    }

    public override PortCliDetail ParsePortDetail(IReadOnlyList<(string Command, string Output)> outputs, Port port)
    {
        var d = new PortCliDetail();
        foreach (var (cmd, text) in outputs.Where(o => o.Command.StartsWith("show interface")))
        {
            var reason = Regex.Match(text, @"(?:State information|Reason)\s*:\s*([^\n]+)", RegexOptions.IgnoreCase);
            if (reason.Success) d.StatusText = reason.Groups[1].Value.Trim();
            if (Regex.IsMatch(text, @"(port[- ]security|port-access).{0,40}(violation|blocked)", RegexOptions.IgnoreCase)) d.PortSecurityViolation = true;
            if (Regex.IsMatch(text, @"(loop-protect|bpdu).{0,40}(disabled|blocked)", RegexOptions.IgnoreCase)) { d.ErrDisabled = true; d.ErrDisabledReason = "loop/BPDU protection"; }
        }
        return d;
    }

    // ---------------------------------------------------------------- command library & changes

    public override IReadOnlyList<LibraryCommand> CommandLibrary(Device device)
    {
        var fam = Detect(device.SysObjectId, device.SysDescr)?.Family;
        if (fam == FamilyCx) return new List<LibraryCommand>
        {
            new(CommandCategory.InterfaceInformation, "Interface summary", "show interface brief"),
            new(CommandCategory.InterfaceInformation, "Interface details", "show interface {if}", NeedsInterface: true),
            new(CommandCategory.VlanInformation, "VLANs", "show vlan"),
            new(CommandCategory.MacAddressTables, "MAC address table", "show mac-address-table"),
            new(CommandCategory.ArpTables, "ARP table", "show arp"),
            new(CommandCategory.NeighborDiscovery, "LLDP neighbors", "show lldp neighbor-info"),
            new(CommandCategory.SystemHealth, "Version", "show version"),
            new(CommandCategory.SystemHealth, "System", "show system"),
            new(CommandCategory.SystemHealth, "Resource utilization", "show system resource-utilization"),
            new(CommandCategory.SystemHealth, "Environment (fans, power, temperature)", "show environment fan", DocumentationVerified: false),
            new(CommandCategory.SystemHealth, "Event log", "show events"),
            new(CommandCategory.SpanningTree, "Spanning tree", "show spanning-tree"),
            new(CommandCategory.LinkAggregation, "LAG/LACP", "show lacp interfaces"),
            new(CommandCategory.PoeDiagnostics, "PoE", "show power-over-ethernet"),
            new(CommandCategory.OpticalDiagnostics, "Transceivers", "show interface transceiver detail"),
            new(CommandCategory.ConfigurationBackup, "Running configuration", "show running-config"),
        };
        if (fam == FamilyAos) return new List<LibraryCommand>
        {
            new(CommandCategory.InterfaceInformation, "Interface summary", "show interfaces brief"),
            new(CommandCategory.InterfaceInformation, "Port counters", "show interfaces {if}", NeedsInterface: true),
            new(CommandCategory.VlanInformation, "VLANs", "show vlans"),
            new(CommandCategory.VlanInformation, "VLANs on port", "show vlans ports {if} detail", NeedsInterface: true, DocumentationVerified: false),
            new(CommandCategory.MacAddressTables, "MAC address table", "show mac-address"),
            new(CommandCategory.ArpTables, "ARP table", "show arp"),
            new(CommandCategory.NeighborDiscovery, "LLDP neighbors", "show lldp info remote-device"),
            new(CommandCategory.SystemHealth, "Version", "show version"),
            new(CommandCategory.SystemHealth, "System information", "show system"),
            new(CommandCategory.SystemHealth, "CPU", "show cpu"),
            new(CommandCategory.SystemHealth, "Event log", "show logging"),
            new(CommandCategory.SpanningTree, "Spanning tree", "show spanning-tree"),
            new(CommandCategory.LinkAggregation, "Trunks", "show trunks"),
            new(CommandCategory.PoeDiagnostics, "PoE summary", "show power-over-ethernet brief"),
            new(CommandCategory.OpticalDiagnostics, "Transceivers", "show interfaces transceiver detail", DocumentationVerified: false),
            new(CommandCategory.ConfigurationBackup, "Running configuration", "show running-config"),
        };
        return Array.Empty<LibraryCommand>();
    }

    ChangePlan? Plan(Device d, Port p, string title, string[] body, string[] rollback, bool disruptive, string impact, CapabilityLevel level)
    {
        var fam = Detect(d.SysObjectId, d.SysDescr)?.Family;
        if (fam is not (FamilyCx or FamilyAos)) return null;
        var exit = fam == FamilyCx ? "end" : "end";
        return new ChangePlan
        {
            Title = title, Device = d.ToString(), Interface = p.Name, Disruptive = disruptive, ServiceImpact = impact, Verification = level,
            Steps = new[] { new CliStep("configure terminal"), new CliStep($"interface {p.Name}") }.Concat(body.Select(b => new CliStep(b))).Append(new CliStep(exit)).ToList(),
            RollbackSteps = new[] { new CliStep("configure terminal"), new CliStep($"interface {p.Name}") }.Concat(rollback.Select(b => new CliStep(b))).Append(new CliStep(exit)).ToList(),
            VerifySteps = new[] { new CliStep(fam == FamilyCx ? $"show interface {p.Name}" : $"show interfaces brief {p.Name}") },
        };
    }

    public override ChangePlan? PlanPortAdminState(Device device, Port port, bool enable)
    {
        var cx = Detect(device.SysObjectId, device.SysDescr)?.Family == FamilyCx;
        var on = cx ? "no shutdown" : "enable";
        var off = cx ? "shutdown" : "disable";
        return Plan(device, port, enable ? "Enable port" : "Disable port", new[] { enable ? on : off }, new[] { enable ? off : on }, !enable,
                    enable ? "The port will come up." : "The connected endpoint loses connectivity until the port is re-enabled.", CapabilityLevel.FullySupported);
    }

    public override ChangePlan? PlanPortDescription(Device device, Port port, string description)
    {
        var cx = Detect(device.SysObjectId, device.SysDescr)?.Family == FamilyCx;
        var desc = SafeDescription(description); var old = SafeDescription(port.Alias);
        string Cmd(string v) => cx ? (v.Length == 0 ? "no description" : $"description {v}") : (v.Length == 0 ? "no name" : $"name \"{v}\"");
        return Plan(device, port, "Edit port description", new[] { Cmd(desc) }, new[] { Cmd(old) }, false, "No traffic impact.", CapabilityLevel.FullySupported);
    }

    public override ChangePlan? PlanPoeRestart(Device device, Port port) =>
        Plan(device, port, "Restart PoE", new[] { "no power-over-ethernet", "power-over-ethernet" }, new[] { "power-over-ethernet" }, true,
             "The powered device loses power and reboots.", CapabilityLevel.NotYetVerified);

    public override IReadOnlyList<CliStep>? ConfigBackupSteps(Device device) =>
        Detect(device.SysObjectId, device.SysDescr)?.Family is FamilyCx or FamilyAos ? new[] { new CliStep("no page"), new CliStep("show running-config") } : null;

    // ---------------------------------------------------------------- compatibility database

    static readonly string[] Refs =
    {
        "AOS-CX Command-Line Interface Guide; AOS-CX REST API v10.x reference",
        "ArubaOS-Switch Management and Configuration Guide (2530/2930F/2930M/3810)",
        "RFC 2863 IF-MIB, RFC 4188 BRIDGE-MIB, RFC 4363 Q-BRIDGE-MIB, RFC 3621 POWER-ETHERNET-MIB, IEEE 802.1AB LLDP-MIB",
    };

    public override IEnumerable<CompatibilityEntry> Compatibility => new[]
    {
        Entry(FamilyCx, "", "Aruba CX 4100i/6000/6100/6200/6300/6400/8xxx", (Capability.RestApi, CapabilityLevel.NotYetVerified), (Capability.HealthMonitoring, CapabilityLevel.PartiallySupported)),
        Entry(FamilyAos, "", "ArubaOS-Switch 2530/2540/2930F/2930M/3810/5400R and compatible ProCurve", (Capability.HealthMonitoring, CapabilityLevel.PartiallySupported)),
        new CompatibilityEntry
        {
            Vendor = Vendor.Aruba, Family = FamilyInstantOn, References = Refs,
            Notes = "Aruba Instant On 1830/1930/1960: cloud/web managed. SNMP monitoring only where enabled; no SSH CLI, so no cable tests, configuration backup or changes from NetEngineer Pro.",
            Capabilities = new()
            {
                [Capability.SnmpV2c] = CapabilityLevel.PartiallySupported, [Capability.SnmpV3] = CapabilityLevel.NotYetVerified, [Capability.Ssh] = CapabilityLevel.NotSupported,
                [Capability.InterfaceMonitoring] = CapabilityLevel.PartiallySupported, [Capability.Lldp] = CapabilityLevel.NotYetVerified, [Capability.Cdp] = CapabilityLevel.NotSupported,
                [Capability.CableDiagnostics] = CapabilityLevel.NotSupported, [Capability.Tdr] = CapabilityLevel.NotSupported, [Capability.CableFaultDistance] = CapabilityLevel.NotSupported,
                [Capability.ConfigBackup] = CapabilityLevel.NotSupported, [Capability.ConfigRestore] = CapabilityLevel.NotSupported, [Capability.ConfigManagement] = CapabilityLevel.NotSupported,
                [Capability.PoeManagement] = CapabilityLevel.NotSupported, [Capability.RestApi] = CapabilityLevel.NotSupported,
            },
        },
    };

    static CompatibilityEntry Entry(string family, string model, string notes, params (Capability, CapabilityLevel)[] specific)
    {
        var caps = new Dictionary<Capability, CapabilityLevel>
        {
            [Capability.SnmpV1] = CapabilityLevel.FullySupported, [Capability.SnmpV2c] = CapabilityLevel.FullySupported, [Capability.SnmpV3] = CapabilityLevel.FullySupported,
            [Capability.Ssh] = CapabilityLevel.FullySupported, [Capability.RestApi] = CapabilityLevel.NotSupported, [Capability.Cdp] = CapabilityLevel.NotSupported,
            [Capability.InterfaceMonitoring] = CapabilityLevel.FullySupported, [Capability.VlanMonitoring] = CapabilityLevel.FullySupported, [Capability.MacTable] = CapabilityLevel.FullySupported,
            [Capability.Lldp] = CapabilityLevel.FullySupported, [Capability.PoeMonitoring] = CapabilityLevel.PartiallySupported, [Capability.PoeManagement] = CapabilityLevel.NotYetVerified,
            [Capability.OpticalDiagnostics] = CapabilityLevel.NotYetVerified,
            [Capability.CableDiagnostics] = CapabilityLevel.NotYetVerified, [Capability.Tdr] = CapabilityLevel.NotYetVerified, [Capability.CableFaultDistance] = CapabilityLevel.NotYetVerified,
            [Capability.ConfigBackup] = CapabilityLevel.FullySupported, [Capability.ConfigRestore] = CapabilityLevel.NotYetVerified, [Capability.ConfigManagement] = CapabilityLevel.PartiallySupported,
            [Capability.FlowTelemetry] = CapabilityLevel.NotYetVerified,
        };
        foreach (var (c, l) in specific) caps[c] = l;
        return new CompatibilityEntry { Vendor = Vendor.Aruba, Family = family, ModelPattern = model, Capabilities = caps, Notes = notes, References = Refs };
    }
}
