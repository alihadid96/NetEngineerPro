using System.Text.RegularExpressions;
using NetEngineerPro.Core.Models;
using NetEngineerPro.Core.Protocols;

namespace NetEngineerPro.Core.Vendors;

/// <summary>Everything an adapter needs to talk to one switch.</summary>
public sealed class AdapterContext
{
    public required Device Device { get; init; }
    public required ISnmpTransport Snmp { get; init; }
    /// <summary>Opens an SSH CLI session, or null when no SSH credentials are configured.</summary>
    public Func<CancellationToken, Task<ICliSession>>? OpenCli { get; init; }
    public string? EnablePassword { get; init; }
    public DataOrigin Origin { get; init; }
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
}

[Flags]
public enum CollectionScope
{
    Identity = 1, Interfaces = 2, Health = 4, MacTable = 8, Neighbors = 16, Vlans = 32, Poe = 64, Optics = 128, Arp = 256,
    Availability = Identity,
    Fast = Identity | Interfaces,
    Full = Identity | Interfaces | Health | MacTable | Neighbors | Vlans | Poe | Optics | Arp,
}

public sealed class DeviceSnapshot
{
    public string SysDescr { get; set; } = "";
    public string SysObjectId { get; set; } = "";
    public string SysName { get; set; } = "";
    public string SysLocation { get; set; } = "";
    public string SysContact { get; set; } = "";
    public long? UptimeSeconds { get; set; }
    public string Family { get; set; } = "";
    public string Model { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string OperatingSystem { get; set; } = "";
    public string FirmwareVersion { get; set; } = "";
    public string HardwareRevision { get; set; } = "";
    public string ManagementMac { get; set; } = "";
    public int StackMembers { get; set; } = 1;
    public List<string> Modules { get; } = new();
    public double? CpuPercent { get; set; }
    public double? MemoryPercent { get; set; }
    public double? TemperatureC { get; set; }
    public string FanStatus { get; set; } = "";
    public string PowerSupplyStatus { get; set; } = "";
    public double? PoeBudgetW { get; set; }
    public double? PoeConsumedW { get; set; }
    public List<Port> Ports { get; } = new();
    public List<MacEntry> Macs { get; } = new();
    public List<ArpEntry> Arp { get; } = new();
    public List<NeighborLink> Neighbors { get; } = new();
    public List<Vlan> Vlans { get; } = new();
    /// <summary>What could not be collected and why (shown to the engineer as "Not Supported"/"Not Available").</summary>
    public List<string> Limitations { get; } = new();
    public HashSet<Capability> ObservedCapabilities { get; } = new();
    public DateTime CollectedUtc { get; set; } = DateTime.UtcNow;
}

public sealed record VendorMatch(Vendor Vendor, string Family, string ReasonText);

/// <summary>Whether an active cable test can run on this port, and what it will do.</summary>
public sealed class CableTestSupport
{
    public CapabilityLevel Level { get; init; }
    public bool Disruptive { get; init; }
    public string Method { get; init; } = "";
    public string Explanation { get; init; } = "";
    public IReadOnlyList<CliStep> Steps { get; init; } = Array.Empty<CliStep>();
    public IReadOnlyList<string> ManualInstructions { get; init; } = Array.Empty<string>();
    public bool CanRun => Steps.Count > 0 && Level is CapabilityLevel.FullySupported or CapabilityLevel.PartiallySupported or CapabilityLevel.NotYetVerified;
}

public enum CommandCategory
{
    InterfaceInformation, VlanInformation, MacAddressTables, ArpTables, NeighborDiscovery, CableDiagnostics,
    PoeDiagnostics, OpticalDiagnostics, SystemHealth, SpanningTree, LinkAggregation, ConfigurationBackup,
}

/// <summary>An entry of the vendor command library. Read-only commands are clearly separated from changes.</summary>
public sealed record LibraryCommand(CommandCategory Category, string Title, string Command, bool ReadOnly = true, bool NeedsInterface = false, string Note = "", bool DocumentationVerified = true)
{
    public string Render(string? iface) => NeedsInterface ? Command.Replace("{if}", iface ?? "<interface>") : Command;
}

/// <summary>A proposed change to a switch. Nothing is executed until the engineer approves the preview.</summary>
public sealed class ChangePlan
{
    public string Title { get; init; } = "";
    public string Device { get; init; } = "";
    public string Interface { get; init; } = "";
    public IReadOnlyList<CliStep> Steps { get; init; } = Array.Empty<CliStep>();
    public IReadOnlyList<CliStep> RollbackSteps { get; init; } = Array.Empty<CliStep>();
    public IReadOnlyList<CliStep> VerifySteps { get; init; } = Array.Empty<CliStep>();
    public string ServiceImpact { get; init; } = "";
    public bool Disruptive { get; init; }
    public CapabilityLevel Verification { get; init; } = CapabilityLevel.NotYetVerified;
    public string Preview => string.Join(Environment.NewLine, Steps.Select(s => s.Command));
}

/// <summary>Extra read-only evidence for one port gathered over the CLI during "Diagnose Port".</summary>
public sealed class PortCliDetail
{
    public bool? ErrDisabled { get; set; }
    public string ErrDisabledReason { get; set; } = "";
    public bool? PortSecurityViolation { get; set; }
    public bool? Dot1xFailed { get; set; }
    public string StatusText { get; set; } = "";
    public List<string> RecentLogLines { get; } = new();
    public double? RxPowerDbm { get; set; }
    public double? TxPowerDbm { get; set; }
    public double? SfpTemperatureC { get; set; }
    public double? SfpVoltage { get; set; }
    public double? SfpBiasMa { get; set; }
    public double? RxLowWarnDbm { get; set; }
    public double? RxLowAlarmDbm { get; set; }
    public double? TxLowWarnDbm { get; set; }
    public double? TxHighWarnDbm { get; set; }
    public string SfpType { get; set; } = "";
    public string SfpVendor { get; set; } = "";
    public string SfpPartNumber { get; set; } = "";
    public string SfpSerial { get; set; } = "";
    public double? WavelengthNm { get; set; }
    public double? PoeWatts { get; set; }
    public string PoeDetail { get; set; } = "";
    public List<(string Command, string Output)> Transcript { get; } = new();
}

public interface IVendorAdapter
{
    /// <summary>Reads err-disable state, port-security, recent log lines and transceiver DOM over the CLI (read-only commands only).</summary>
    Task<PortCliDetail?> ReadPortDetailAsync(AdapterContext ctx, Port port, CancellationToken ct = default);
    PortCliDetail ParsePortDetail(IReadOnlyList<(string Command, string Output)> outputs, Port port);
    /// <summary>Adds the session preamble the platform needs (e.g. "enable" on NETGEAR) in front of CLI steps.</summary>
    IReadOnlyList<CliStep> WithSessionPreamble(AdapterContext ctx, IReadOnlyList<CliStep> steps);
    Vendor Vendor { get; }
    string Name { get; }
    /// <summary>Returns a match if sysObjectID/sysDescr identify one of this vendor's supported families.</summary>
    VendorMatch? Detect(string sysObjectId, string sysDescr);
    Task<DeviceSnapshot> CollectAsync(AdapterContext ctx, CollectionScope scope, CancellationToken ct = default);
    CableTestSupport GetCableTestSupport(Device device, Port port);
    /// <summary>Runs the active test. Callers must have obtained explicit confirmation when <see cref="CableTestSupport.Disruptive"/>.</summary>
    Task<CableTestResult> RunCableTestAsync(AdapterContext ctx, Port port, CancellationToken ct = default);
    CableTestResult ParseCableTest(string raw, Device device, Port port);
    IReadOnlyList<LibraryCommand> CommandLibrary(Device device);
    ChangePlan? PlanPortAdminState(Device device, Port port, bool enable);
    ChangePlan? PlanPortDescription(Device device, Port port, string description);
    ChangePlan? PlanPoeRestart(Device device, Port port);
    IReadOnlyList<CliStep>? ConfigBackupSteps(Device device);
    /// <summary>Removes prompts/echo and leaves only the configuration text.</summary>
    string ExtractConfiguration(string raw);
    IEnumerable<CompatibilityEntry> Compatibility { get; }
}

/// <summary>One row of the vendor capability database (family/model/firmware specific).</summary>
public sealed class CompatibilityEntry
{
    public Vendor Vendor { get; init; }
    public string Family { get; init; } = "";
    /// <summary>Regex matched against the model name; "" matches any model of the family.</summary>
    public string ModelPattern { get; init; } = "";
    public string FirmwarePattern { get; init; } = "";
    public Dictionary<Capability, CapabilityLevel> Capabilities { get; init; } = new();
    public string Notes { get; init; } = "";
    public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();
    /// <summary>False until the capability set has been tested against real hardware and firmware (spec §51).</summary>
    public bool HardwareVerified { get; init; }

    public CapabilityLevel Get(Capability c) => Capabilities.TryGetValue(c, out var l) ? l : CapabilityLevel.NotYetVerified;

    public bool Matches(string family, string model, string firmware) =>
        string.Equals(Family, family, StringComparison.OrdinalIgnoreCase)
        && (ModelPattern == "" || Regex.IsMatch(model ?? "", ModelPattern, RegexOptions.IgnoreCase))
        && (FirmwarePattern == "" || Regex.IsMatch(firmware ?? "", FirmwarePattern, RegexOptions.IgnoreCase));

    public int Specificity => (ModelPattern == "" ? 0 : 2) + (FirmwarePattern == "" ? 0 : 1);
}
