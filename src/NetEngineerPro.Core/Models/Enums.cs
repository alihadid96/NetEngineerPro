namespace NetEngineerPro.Core.Models;

/// <summary>The only four manufacturers NetEngineer Pro manages. Anything else is reported as Unsupported.</summary>
public enum Vendor { Unknown = 0, Huawei = 1, Cisco = 2, Aruba = 3, Netgear = 4 }

public enum DeviceRole { Unknown, Access, Distribution, Core }

/// <summary>
/// Device status. Monitoring failures (AuthFailed, MonitoringError) are deliberately separate from
/// Offline/Unreachable: an SNMP authentication error never makes a switch "offline".
/// </summary>
public enum DeviceStatus { Unknown, Online, Unreachable, Offline, AuthFailed, MonitoringError, Unsupported, Stale }

public enum PortMediaType { Unknown, Rj45, Sfp, SfpPlus, Sfp28, Qsfp, Qsfp28, Combo, Management, Stack }

public enum AdminStatus { Unknown = 0, Up = 1, Down = 2, Testing = 3 }

/// <summary>IF-MIB ifOperStatus values (RFC 2863).</summary>
public enum OperStatus { Unknown = 0, Up = 1, Down = 2, Testing = 3, UnknownState = 4, Dormant = 5, NotPresent = 6, LowerLayerDown = 7 }

public enum DuplexMode { Unknown, Half, Full }

public enum SwitchportMode { Unknown, Access, Trunk, Hybrid, Routed }

public enum Severity { Critical = 0, Major = 1, Minor = 2, Warning = 3, Info = 4 }

/// <summary>Confidence categories required by the specification. No percentages are ever invented.</summary>
public enum Confidence { Confirmed, HighlyProbable, Possible, InsufficientInformation, Unknown }

public enum CapabilityLevel { FullySupported, PartiallySupported, NotSupported, NotYetVerified }

public enum Capability
{
    SnmpV1, SnmpV2c, SnmpV3, Ssh, RestApi,
    InterfaceMonitoring, HealthMonitoring, VlanMonitoring, MacTable, Lldp, Cdp,
    CableDiagnostics, Tdr, CableFaultDistance,
    PoeMonitoring, PoeManagement, OpticalDiagnostics,
    ConfigBackup, ConfigRestore, ConfigManagement, FlowTelemetry,
}

public enum CablePairStatus { Normal, Open, Short, ImpedanceMismatch, Crosstalk, NotCompleted, NotSupported, Unknown }

public enum DataOrigin { Live, Simulated }

public enum NeighborProtocol { Lldp, Cdp }

/// <summary>Every problem the diagnostic engine is able to report (spec §11).</summary>
public enum ProblemType
{
    Healthy,
    CableDisconnected,
    EthernetCableDamaged,
    OpenCablePair,
    ShortedCablePair,
    DamagedConnector,
    PatchPanelProblem,
    ExcessiveCableLength,
    PoorCableTermination,
    SuspectedFaultySwitchPort,
    RemoteNicFailure,
    RemoteDevicePoweredOff,
    RemoteInterfaceDisabled,
    SpeedMismatch,
    DuplexMismatch,
    AutoNegotiationProblem,
    AdministrativelyDisabled,
    ErrDisabled,
    PortSecurityViolation,
    Dot1xAuthenticationFailure,
    VlanConfigurationProblem,
    SpanningTreeBlocking,
    LinkAggregationProblem,
    ExcessiveCrcErrors,
    ElectricalInterferenceSuspected,
    UnstablePhysicalConnection,
    PoeOverload,
    InsufficientPoePower,
    SfpFailure,
    FiberCableProblem,
    LowOpticalSignal,
    UnsupportedTransceiver,
    HighUtilization,
    PacketDiscards,
    SpeedDowngrade,
    SwitchUnreachable,
    UplinkFailure,
    UnexpectedDisconnection,
    HighCpu,
    HighMemory,
    HighTemperature,
    FanFailure,
    PowerSupplyFailure,
    MonitoringAuthFailure,
    StaleMonitoringData,
    UnknownCause,
}

/// <summary>What a port looks like on the front-panel view. Several indicators can be combined.</summary>
public enum PortVisualState { Connected, Disconnected, ConfirmedFault, SuspectedFault, HighErrors, AdminDisabled, Unknown }

[Flags]
public enum PortIndicators
{
    None = 0,
    Uplink = 1,
    Poe = 2,
    Locked = 4,
    Reserved = 8,
    Lag = 16,
}

public enum AlarmType
{
    SwitchUnreachable, SwitchRecovered, AuthenticationFailure, InterfaceDown, UnexpectedPortDisconnection, UplinkFailure,
    CableFault, SuspectedPortFault, HighCrcErrors, ExcessiveDiscards, LinkFlapping, HighCpu, HighMemory, HighTemperature,
    PowerSupplyFailure, FanFailure, PoeOverload, OpticalDegradation, VlanMismatch, SpanningTreeChange, SuspectedLoop,
    ConfigurationChanged, DuplicateIp, UnexpectedEndpoint, BackupFailed,
}

public enum UserRole { Administrator, NetworkEngineer, NetworkOperator, ReadOnlyViewer, Auditor }

public enum Permission
{
    View, RunPassiveDiagnostics, RunDisruptiveDiagnostics, ChangePortState, RestartPoe, ChangeConfiguration,
    RestoreConfiguration, ManageCredentials, ManageDevices, ManageUsers, ViewAudit, AcknowledgeAlarms,
}

public enum SnmpVersion { V1, V2c, V3 }
public enum SnmpAuthProtocol { None, Md5, Sha1, Sha256, Sha384, Sha512 }
public enum SnmpPrivProtocol { None, Des, Aes128, Aes192, Aes256 }
