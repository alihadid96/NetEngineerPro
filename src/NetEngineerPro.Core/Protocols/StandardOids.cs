namespace NetEngineerPro.Core.Protocols;

/// <summary>
/// Standard MIB object identifiers used by every vendor adapter. Each entry cites its MIB module and RFC;
/// see docs/vendor-reference.md. No vendor-private OIDs live here.
/// </summary>
public static class Oids
{
    // SNMPv2-MIB (RFC 3418)
    public const string SysDescr = "1.3.6.1.2.1.1.1.0";
    public const string SysObjectId = "1.3.6.1.2.1.1.2.0";
    public const string SysUpTime = "1.3.6.1.2.1.1.3.0";
    public const string SysContact = "1.3.6.1.2.1.1.4.0";
    public const string SysName = "1.3.6.1.2.1.1.5.0";
    public const string SysLocation = "1.3.6.1.2.1.1.6.0";

    // IF-MIB ifTable (RFC 2863)
    public const string IfDescr = "1.3.6.1.2.1.2.2.1.2";
    public const string IfType = "1.3.6.1.2.1.2.2.1.3";
    public const string IfMtu = "1.3.6.1.2.1.2.2.1.4";
    public const string IfSpeed = "1.3.6.1.2.1.2.2.1.5";
    public const string IfPhysAddress = "1.3.6.1.2.1.2.2.1.6";
    public const string IfAdminStatus = "1.3.6.1.2.1.2.2.1.7";
    public const string IfOperStatus = "1.3.6.1.2.1.2.2.1.8";
    public const string IfLastChange = "1.3.6.1.2.1.2.2.1.9";
    public const string IfInOctets = "1.3.6.1.2.1.2.2.1.10";
    public const string IfInUcastPkts = "1.3.6.1.2.1.2.2.1.11";
    public const string IfInDiscards = "1.3.6.1.2.1.2.2.1.13";
    public const string IfInErrors = "1.3.6.1.2.1.2.2.1.14";
    public const string IfOutOctets = "1.3.6.1.2.1.2.2.1.16";
    public const string IfOutDiscards = "1.3.6.1.2.1.2.2.1.19";
    public const string IfOutErrors = "1.3.6.1.2.1.2.2.1.20";

    // IF-MIB ifXTable (RFC 2863)
    public const string IfName = "1.3.6.1.2.1.31.1.1.1.1";
    public const string IfInMulticastPkts = "1.3.6.1.2.1.31.1.1.1.2";
    public const string IfInBroadcastPkts = "1.3.6.1.2.1.31.1.1.1.3";
    public const string IfHCInOctets = "1.3.6.1.2.1.31.1.1.1.6";
    public const string IfHCInUcastPkts = "1.3.6.1.2.1.31.1.1.1.7";
    public const string IfHCOutOctets = "1.3.6.1.2.1.31.1.1.1.10";
    public const string IfHighSpeed = "1.3.6.1.2.1.31.1.1.1.15";
    public const string IfAlias = "1.3.6.1.2.1.31.1.1.1.18";

    // EtherLike-MIB dot3StatsTable (RFC 3635)
    public const string Dot3StatsFcsErrors = "1.3.6.1.2.1.10.7.2.1.3";
    public const string Dot3StatsDuplexStatus = "1.3.6.1.2.1.10.7.2.1.19"; // 1 unknown, 2 halfDuplex, 3 fullDuplex

    // ENTITY-MIB entPhysicalTable (RFC 6933)
    public const string EntPhysicalDescr = "1.3.6.1.2.1.47.1.1.1.1.2";
    public const string EntPhysicalContainedIn = "1.3.6.1.2.1.47.1.1.1.1.4";
    public const string EntPhysicalClass = "1.3.6.1.2.1.47.1.1.1.1.5"; // 3 chassis, 6 powerSupply, 7 fan, 8 sensor, 9 module, 10 port, 11 stack
    public const string EntPhysicalName = "1.3.6.1.2.1.47.1.1.1.1.7";
    public const string EntPhysicalHardwareRev = "1.3.6.1.2.1.47.1.1.1.1.8";
    public const string EntPhysicalFirmwareRev = "1.3.6.1.2.1.47.1.1.1.1.9";
    public const string EntPhysicalSoftwareRev = "1.3.6.1.2.1.47.1.1.1.1.10";
    public const string EntPhysicalSerialNum = "1.3.6.1.2.1.47.1.1.1.1.11";
    public const string EntPhysicalMfgName = "1.3.6.1.2.1.47.1.1.1.1.12";
    public const string EntPhysicalModelName = "1.3.6.1.2.1.47.1.1.1.1.13";
    // ENTITY-MIB entAliasMappingTable: maps entPhysicalIndex of a port to its ifIndex
    public const string EntAliasMappingIdentifier = "1.3.6.1.2.1.47.1.3.2.1.2";

    // ENTITY-SENSOR-MIB entPhySensorTable (RFC 3433)
    public const string EntPhySensorType = "1.3.6.1.2.1.99.1.1.1.1";      // 8 = celsius
    public const string EntPhySensorScale = "1.3.6.1.2.1.99.1.1.1.2";     // 9 = units
    public const string EntPhySensorPrecision = "1.3.6.1.2.1.99.1.1.1.3";
    public const string EntPhySensorValue = "1.3.6.1.2.1.99.1.1.1.4";
    public const string EntPhySensorOperStatus = "1.3.6.1.2.1.99.1.1.1.5"; // 1 ok, 2 unavailable, 3 nonoperational

    // BRIDGE-MIB (RFC 4188)
    public const string Dot1dBasePortIfIndex = "1.3.6.1.2.1.17.1.4.1.2";
    public const string Dot1dStpPortState = "1.3.6.1.2.1.17.2.15.1.3";   // 1 disabled 2 blocking 3 listening 4 learning 5 forwarding 6 broken
    public const string Dot1dTpFdbPort = "1.3.6.1.2.1.17.4.3.1.2";
    public const string Dot1dTpFdbStatus = "1.3.6.1.2.1.17.4.3.1.3";     // 3 learned

    // Q-BRIDGE-MIB (RFC 4363)
    public const string Dot1qTpFdbPort = "1.3.6.1.2.1.17.7.1.2.2.1.2";
    public const string Dot1qTpFdbStatus = "1.3.6.1.2.1.17.7.1.2.2.1.3";
    public const string Dot1qVlanStaticName = "1.3.6.1.2.1.17.7.1.4.3.1.1";
    public const string Dot1qVlanStaticEgressPorts = "1.3.6.1.2.1.17.7.1.4.3.1.2";
    public const string Dot1qVlanStaticUntaggedPorts = "1.3.6.1.2.1.17.7.1.4.3.1.4";
    public const string Dot1qPvid = "1.3.6.1.2.1.17.7.1.4.5.1.1";
    public const string Dot1qVlanFdbId = "1.3.6.1.2.1.17.7.1.4.2.1.3";

    // IP-MIB (RFC 4293)
    public const string IpNetToMediaPhysAddress = "1.3.6.1.2.1.4.22.1.2";
    public const string IpNetToPhysicalPhysAddress = "1.3.6.1.2.1.4.35.1.4";
    public const string IpAdEntIfIndex = "1.3.6.1.2.1.4.20.1.2";

    // LLDP-MIB (IEEE 802.1AB) lldpRemTable, index = timeMark.localPortNum.remIndex
    public const string LldpRemChassisId = "1.0.8802.1.1.2.1.4.1.1.5";
    public const string LldpRemPortId = "1.0.8802.1.1.2.1.4.1.1.7";
    public const string LldpRemPortDesc = "1.0.8802.1.1.2.1.4.1.1.8";
    public const string LldpRemSysName = "1.0.8802.1.1.2.1.4.1.1.9";
    public const string LldpRemSysDesc = "1.0.8802.1.1.2.1.4.1.1.10";
    public const string LldpRemSysCapEnabled = "1.0.8802.1.1.2.1.4.1.1.12";
    public const string LldpLocPortId = "1.0.8802.1.1.2.1.3.7.1.3";
    public const string LldpLocPortDesc = "1.0.8802.1.1.2.1.3.7.1.4";
    public const string LldpRemManAddrIfSubtype = "1.0.8802.1.1.2.1.4.2.1.3";

    // POWER-ETHERNET-MIB (RFC 3621), pethPsePortTable index = groupIndex.portIndex
    public const string PethPsePortAdminEnable = "1.3.6.1.2.1.105.1.1.1.3";
    public const string PethPsePortDetectionStatus = "1.3.6.1.2.1.105.1.1.1.6"; // 1 disabled 2 searching 3 deliveringPower 4 fault 5 test 6 otherFault
    public const string PethPsePortPowerClassifications = "1.3.6.1.2.1.105.1.1.1.10"; // 1..5 = class0..class4
    public const string PethMainPsePower = "1.3.6.1.2.1.105.1.3.1.1.2";             // watts
    public const string PethMainPseOperStatus = "1.3.6.1.2.1.105.1.3.1.1.3";
    public const string PethMainPseConsumptionPower = "1.3.6.1.2.1.105.1.3.1.1.4";  // watts

    // RMON-MIB etherStatsTable (RFC 2819)
    public const string EtherStatsCrcAlignErrors = "1.3.6.1.2.1.16.1.1.1.8";

    /// <summary>IANAifType values that represent physical Ethernet ports (ethernetCsmacd, gigabitEthernet, fastEther, fastEtherFX).</summary>
    public static readonly HashSet<int> PhysicalEthernetTypes = new() { 6, 62, 69, 117 };
    public const int IfTypeLag = 161;      // ieee8023adLag
    public const int IfTypeL2Vlan = 135;
    public const int IfTypeL3Vlan = 136;
    public const int IfTypePropVirtual = 53;
    public const int IfTypeSoftwareLoopback = 24;
}
