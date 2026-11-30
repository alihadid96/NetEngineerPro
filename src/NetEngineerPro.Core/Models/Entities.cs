namespace NetEngineerPro.Core.Models;

/// <summary>An independent network environment (head office, branch, customer network, the demo network...).</summary>
public class NetworkProject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string Description { get; set; } = "";
    public string Language { get; set; } = "en";
    /// <summary>Simulation projects contain only simulated data and are never mixed with live monitoring.</summary>
    public bool IsSimulation { get; set; }
    /// <summary>Comma/newline separated authorized management ranges (CIDR, ranges or single IPs). Active operations are restricted to these.</summary>
    public string AuthorizedRanges { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public bool MonitoringEnabled { get; set; } = true;
}

public class Site
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public string Country { get; set; } = "";
    public string City { get; set; } = "";
    public string Address { get; set; } = "";
}

/// <summary>Reusable credentials. Every secret is stored only in protected (DPAPI) form.</summary>
public class CredentialProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public SnmpVersion SnmpVersion { get; set; } = SnmpVersion.V3;
    public int SnmpPort { get; set; } = 161;
    public byte[]? SnmpCommunityProtected { get; set; }
    public string SnmpV3User { get; set; } = "";
    public SnmpAuthProtocol SnmpAuth { get; set; } = SnmpAuthProtocol.Sha256;
    public byte[]? SnmpAuthKeyProtected { get; set; }
    public SnmpPrivProtocol SnmpPriv { get; set; } = SnmpPrivProtocol.Aes128;
    public byte[]? SnmpPrivKeyProtected { get; set; }
    public string SshUser { get; set; } = "";
    public int SshPort { get; set; } = 22;
    public byte[]? SshPasswordProtected { get; set; }
    public byte[]? SshPrivateKeyProtected { get; set; }
    public byte[]? EnablePasswordProtected { get; set; }
    public int TimeoutMs { get; set; } = 3000;
    public int Retries { get; set; } = 1;
    public override string ToString() => Name;
}

public class Device
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid? CredentialProfileId { get; set; }
    public string Hostname { get; set; } = "";
    public string ManagementIp { get; set; } = "";
    public string ManagementMac { get; set; } = "";
    public Vendor Vendor { get; set; }
    public string Model { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string OperatingSystem { get; set; } = "";
    public string FirmwareVersion { get; set; } = "";
    public string HardwareRevision { get; set; } = "";
    public string SysObjectId { get; set; } = "";
    public string SysDescr { get; set; } = "";
    public string SysLocation { get; set; } = "";
    public string SysContact { get; set; } = "";
    public long? UptimeSeconds { get; set; }
    public DeviceRole Role { get; set; }
    public DeviceStatus Status { get; set; }
    public string StatusDetail { get; set; } = "";
    public string Country { get; set; } = "";
    public string City { get; set; } = "";
    public string Site { get; set; } = "";
    public string Building { get; set; } = "";
    public string Floor { get; set; } = "";
    public string Cabinet { get; set; } = "";
    public string Department { get; set; } = "";
    public string Customer { get; set; } = "";
    public string AssetTag { get; set; } = "";
    public double? CpuPercent { get; set; }
    public double? MemoryPercent { get; set; }
    public double? TemperatureC { get; set; }
    public string FanStatus { get; set; } = "";
    public string PowerSupplyStatus { get; set; } = "";
    public double? PoeBudgetW { get; set; }
    public double? PoeConsumedW { get; set; }
    public int StackMembers { get; set; } = 1;
    public string Modules { get; set; } = "";
    public string SupportedProtocols { get; set; } = "";
    public DateTime? LastPolledUtc { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DataOrigin Origin { get; set; }
    public string SshHostKeyFingerprint { get; set; } = "";
    public bool MonitoringEnabled { get; set; } = true;
    public string Notes { get; set; } = "";
    public override string ToString() => string.IsNullOrEmpty(Hostname) ? ManagementIp : Hostname;
}

/// <summary>One switch interface with the latest collected state. Unknown values stay null — never invented.</summary>
public class Port
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public int IfIndex { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Alias { get; set; } = "";
    public int IfType { get; set; }
    public int Unit { get; set; } = 1;
    public int PortNumber { get; set; }
    public PortMediaType MediaType { get; set; }
    public bool IsPhysical { get; set; } = true;
    public AdminStatus AdminStatus { get; set; }
    public OperStatus OperStatus { get; set; }
    public long? SpeedMbps { get; set; }
    public long? MaxSpeedMbps { get; set; }
    public DuplexMode Duplex { get; set; }
    public bool? AutoNegotiation { get; set; }
    public int? Mtu { get; set; }
    public string PhysAddress { get; set; } = "";
    public SwitchportMode Mode { get; set; }
    public int? AccessVlan { get; set; }
    public int? NativeVlan { get; set; }
    public string AllowedVlans { get; set; } = "";
    public int? VoiceVlan { get; set; }
    public bool IsUplink { get; set; }
    public string UplinkReason { get; set; } = "";
    public ulong? InOctets { get; set; }
    public ulong? OutOctets { get; set; }
    public ulong? InUcastPkts { get; set; }
    public ulong? InErrors { get; set; }
    public ulong? OutErrors { get; set; }
    public ulong? CrcErrors { get; set; }
    public ulong? InDiscards { get; set; }
    public ulong? OutDiscards { get; set; }
    public ulong? InBroadcast { get; set; }
    public ulong? InMulticast { get; set; }
    public double? InBps { get; set; }
    public double? OutBps { get; set; }
    public double? UtilizationPercent { get; set; }
    public double? CrcPerMinute { get; set; }
    public double? ErrorsPerMinute { get; set; }
    public double? DiscardsPerMinute { get; set; }
    public int FlapCount24h { get; set; }
    public long? LastChangeTicks { get; set; }
    public DateTime? LastLinkUpUtc { get; set; }
    public DateTime? LastLinkDownUtc { get; set; }
    public DateTime? LastConnectedUtc { get; set; }
    public DateTime? FirstObservedUtc { get; set; }
    public bool EverConnected { get; set; }
    public DateTime? LastPolledUtc { get; set; }
    public bool ErrDisabled { get; set; }
    public string ErrDisabledReason { get; set; } = "";
    public bool? PortSecurityEnabled { get; set; }
    public bool PortSecurityViolation { get; set; }
    public string AuthenticationStatus { get; set; } = "";
    public string StpState { get; set; } = "";
    public string LagName { get; set; } = "";
    public bool? PoeCapable { get; set; }
    public bool? PoeAdminEnabled { get; set; }
    public string PoeStatus { get; set; } = "";
    public double? PoeWatts { get; set; }
    public double? PoeAllocatedWatts { get; set; }
    public string PoeClass { get; set; } = "";
    public bool? SfpPresent { get; set; }
    public string SfpType { get; set; } = "";
    public string SfpVendor { get; set; } = "";
    public string SfpPartNumber { get; set; } = "";
    public string SfpSerial { get; set; } = "";
    public double? SfpWavelengthNm { get; set; }
    public double? SfpTemperatureC { get; set; }
    public double? SfpVoltage { get; set; }
    public double? SfpBiasMa { get; set; }
    public double? RxPowerDbm { get; set; }
    public double? TxPowerDbm { get; set; }
    public double? RxLowWarnDbm { get; set; }
    public double? RxLowAlarmDbm { get; set; }
    public double? TxLowWarnDbm { get; set; }
    public double? TxHighWarnDbm { get; set; }
    public bool UnsupportedTransceiver { get; set; }
    public string NeighborName { get; set; } = "";
    public string NeighborPort { get; set; } = "";
    public string NeighborProtocol { get; set; } = "";
    public string NeighborPlatform { get; set; } = "";
    public int EndpointCount { get; set; }
    public bool Reserved { get; set; }
    public string ReservedFor { get; set; } = "";
    public string ReservedBy { get; set; } = "";
    public DateTime? ReservedUtc { get; set; }
    public override string ToString() => Name;
}

public class MacEntry
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid DeviceId { get; set; }
    public int IfIndex { get; set; }
    public string PortName { get; set; } = "";
    public string Mac { get; set; } = "";
    public int? Vlan { get; set; }
    public string IpAddress { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public bool OnUplink { get; set; }
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public bool Current { get; set; } = true;
}

public class ArpEntry
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid DeviceId { get; set; }
    public string IpAddress { get; set; } = "";
    public string Mac { get; set; } = "";
    public int IfIndex { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

public class NeighborLink
{
    public long Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid DeviceId { get; set; }
    public int LocalIfIndex { get; set; }
    public string LocalPort { get; set; } = "";
    public NeighborProtocol Protocol { get; set; }
    public string RemoteName { get; set; } = "";
    public string RemotePort { get; set; } = "";
    public string RemoteAddress { get; set; } = "";
    public string RemotePlatform { get; set; } = "";
    public string RemoteChassisId { get; set; } = "";
    public string RemoteCapabilities { get; set; } = "";
    public DateTime LastSeenUtc { get; set; }
}

public class Vlan
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public int VlanId { get; set; }
    public string Name { get; set; } = "";
}

public class CablePair
{
    public string Pair { get; set; } = "";
    public CablePairStatus Status { get; set; }
    public double? LengthMeters { get; set; }
    public double? AccuracyMeters { get; set; }
    public double? FaultDistanceMeters { get; set; }
}

public class CableTestResult
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public int IfIndex { get; set; }
    public string PortName { get; set; } = "";
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public List<CablePair> Pairs { get; set; } = new();
    public double? CableLengthMeters { get; set; }
    public string Method { get; set; } = "";
    public string RawOutput { get; set; } = "";
    public string Interpretation { get; set; } = "";
    public bool Completed { get; set; }
    public string Error { get; set; } = "";
    public DataOrigin Origin { get; set; }

    public bool AllPairs(CablePairStatus s) => Pairs.Count > 0 && Pairs.All(p => p.Status == s);
    public bool AnyPair(CablePairStatus s) => Pairs.Any(p => p.Status == s);
}

public class Alarm
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid? DeviceId { get; set; }
    public int? IfIndex { get; set; }
    public string DeviceName { get; set; } = "";
    public string PortName { get; set; } = "";
    public AlarmType Type { get; set; }
    public Severity Severity { get; set; }
    public string Message { get; set; } = "";
    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public int Count { get; set; } = 1;
    public bool Acknowledged { get; set; }
    public string AcknowledgedBy { get; set; } = "";
    public string AssignedTo { get; set; } = "";
    public string Comment { get; set; } = "";
    public bool Cleared { get; set; }
    public DateTime? ClearedUtc { get; set; }
    public bool Suppressed { get; set; }
    /// <summary>Correlation: downstream alarms are grouped under the probable upstream failure.</summary>
    public Guid? ParentAlarmId { get; set; }
    public DataOrigin Origin { get; set; }
    public string Key => $"{Type}|{DeviceId}|{IfIndex}";
}

public class PortSample
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public int IfIndex { get; set; }
    public DateTime TimestampUtc { get; set; }
    public bool OperUp { get; set; }
    public double? InBps { get; set; }
    public double? OutBps { get; set; }
    public double? CrcPerMinute { get; set; }
    public double? ErrorsPerMinute { get; set; }
    public double? PoeWatts { get; set; }
    public double? RxPowerDbm { get; set; }
}

public class DeviceSample
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public DateTime TimestampUtc { get; set; }
    public bool Reachable { get; set; }
    public double? CpuPercent { get; set; }
    public double? MemoryPercent { get; set; }
    public double? TemperatureC { get; set; }
    public double? PoeConsumedW { get; set; }
    public double? ResponseMs { get; set; }
}

/// <summary>Port up/down transitions — the source for flap counts, timelines and "unused for N days".</summary>
public class PortEvent
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public int IfIndex { get; set; }
    public DateTime TimestampUtc { get; set; }
    public string Event { get; set; } = "";
    public string Detail { get; set; } = "";
}

public class ConfigBackup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Trigger { get; set; } = "Manual";
    public bool Success { get; set; }
    public string Error { get; set; } = "";
    /// <summary>Configuration text encrypted with the credential protector (backups contain secrets/hashes).</summary>
    public byte[]? ContentProtected { get; set; }
    public string Sha256 { get; set; } = "";
    public int Lines { get; set; }
}

public class AuditEntry
{
    public long Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string User { get; set; } = "";
    public Guid? ProjectId { get; set; }
    public Guid? DeviceId { get; set; }
    public string DeviceName { get; set; } = "";
    public string Interface { get; set; } = "";
    public string Operation { get; set; } = "";
    public string PreviousConfiguration { get; set; } = "";
    public string ProposedConfiguration { get; set; } = "";
    public string Result { get; set; } = "";
    public string Approval { get; set; } = "";
    public string RollbackResult { get; set; } = "";
    /// <summary>Hash chain (previous hash + this record) — any edit or deletion of a record breaks the chain.</summary>
    public string ChainHash { get; set; } = "";
}

public class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string WindowsAccount { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public UserRole Role { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>Result of a full port diagnosis or a health-scan finding.</summary>
public class Diagnosis
{
    public ProblemType Problem { get; set; }
    public Severity Severity { get; set; }
    public Confidence Confidence { get; set; }
    public string ProbableCause { get; set; } = "";
    public List<string> Evidence { get; set; } = new();
    public List<string> Recommendations { get; set; } = new();
    public List<string> AdditionalTests { get; set; } = new();
    public double? FaultDistanceMeters { get; set; }
    public bool PhysicalInterventionRequired { get; set; }
    public override string ToString() => $"{Problem} ({Confidence}, {Severity})";
}

/// <summary>Row of the central fault table (Network Health Scan).</summary>
public class FaultRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid DeviceId { get; set; }
    public int? IfIndex { get; set; }
    public string Site { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public Vendor Vendor { get; set; }
    public string IpAddress { get; set; } = "";
    public string Interface { get; set; } = "";
    public ProblemType Problem { get; set; }
    public Severity Severity { get; set; }
    public Confidence Confidence { get; set; }
    public string Evidence { get; set; } = "";
    public string Recommendation { get; set; } = "";
    public DateTime FirstDetectedUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastDetectedUtc { get; set; } = DateTime.UtcNow;
    public string ResolutionStatus { get; set; } = "Open";
    public int ImpactScore { get; set; }
    public DataOrigin Origin { get; set; }
}
