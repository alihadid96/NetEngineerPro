# Vendor reference and compatibility

NetEngineer Pro supports **Huawei, Cisco, Aruba and NETGEAR only**. Devices from other manufacturers are shown as neighbors or
endpoints but are not managed. The authoritative matrix is in the application (**Settings → Compatibility**) and is generated
from the adapters' `Compatibility` entries.

**Hardware verification:** every family is currently marked **Not yet verified** on real hardware. Behaviour was validated
against vendor documentation and the built-in simulator; please report results from real equipment so entries can be marked verified.

## Capability matrix (generated from the adapters)

✔ Fully supported · ◐ Partially supported · ✖ Not supported · ? Not yet verified. A model-specific row overrides the family row.

| Vendor | Family | Models | SnmpV1 | SnmpV2c | SnmpV3 | Ssh | RestApi | InterfaceMonitoring | HealthMonitoring | VlanMonitoring | MacTable | Lldp | Cdp | CableDiagnostics | Tdr | CableFaultDistance | PoeMonitoring | PoeManagement | OpticalDiagnostics | ConfigBackup | ConfigRestore | ConfigManagement | FlowTelemetry |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Huawei | S Series (VRP) | all | ✔ | ✔ | ✔ | ✔ | ✖ | ✔ | ✔ | ✔ | ✔ | ✔ | ✖ | ✔ | ✔ | ✔ | ◐ | ◐ | ◐ | ✔ | ? | ◐ | ? |
| Huawei | S Series (VRP) | `^S1720` | ✔ | ✔ | ✔ | ◐ | ✖ | ✔ | ✔ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ◐ | ? | ◐ | ✔ | ? | ◐ | ? |
| Huawei | CloudEngine (VRP) | all | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ✔ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ✖ | ✖ | ◐ | ✔ | ? | ◐ | ? |
| Cisco | Catalyst IOS | all | ✔ | ✔ | ✔ | ✔ | ✖ | ✔ | ✔ | ✔ | ◐ | ✔ | ✔ | ✔ | ✔ | ✔ | ◐ | ✔ | ◐ | ✔ | ? | ◐ | ? |
| Cisco | Catalyst IOS-XE | all | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ✔ | ✔ | ◐ | ✔ | ✔ | ✔ | ✔ | ✔ | ◐ | ✔ | ◐ | ✔ | ? | ◐ | ? |
| Cisco | Nexus NX-OS | all | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ✔ | ✔ | ◐ | ✔ | ✔ | ? | ? | ? | ✖ | ✖ | ◐ | ✔ | ? | ◐ | ? |
| Cisco | Cisco Business | all | ✔ | ✔ | ✔ | ◐ | ✖ | ✔ | ✔ | ✔ | ◐ | ✔ | ✔ | ◐ | ? | ? | ◐ | ? | ◐ | ✔ | ? | ◐ | ? |
| Cisco | Cisco Small Business | all | ✔ | ✔ | ✔ | ◐ | ✖ | ✔ | ✔ | ✔ | ◐ | ✔ | ✔ | ◐ | ? | ? | ◐ | ? | ◐ | ✔ | ? | ◐ | ? |
| Aruba | AOS-CX | all | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ◐ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ◐ | ? | ? | ✔ | ? | ◐ | ? |
| Aruba | ArubaOS-Switch | all | ✔ | ✔ | ✔ | ✔ | ✖ | ✔ | ◐ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ◐ | ? | ? | ✔ | ? | ◐ | ? |
| Aruba | Instant On | all | ? | ◐ | ? | ✖ | ✖ | ◐ | ? | ? | ? | ? | ✖ | ✖ | ✖ | ✖ | ? | ✖ | ? | ✖ | ✖ | ✖ | ? |
| Netgear | Fully Managed | `^M4250` | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ◐ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ◐ | ? | ? | ◐ | ? | ◐ | ? |
| Netgear | Fully Managed | `^M4300` | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ◐ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ◐ | ? | ? | ◐ | ? | ◐ | ? |
| Netgear | Fully Managed | `^M4350` | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ◐ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ◐ | ? | ? | ◐ | ? | ◐ | ? |
| Netgear | Fully Managed | all | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ◐ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ◐ | ? | ? | ◐ | ? | ◐ | ? |
| Netgear | M4500 | all | ✔ | ✔ | ✔ | ✔ | ? | ✔ | ◐ | ✔ | ✔ | ✔ | ✖ | ? | ? | ? | ✖ | ✖ | ? | ? | ? | ◐ | ? |
| Netgear | Smart Managed | all | ◐ | ✔ | ? | ✖ | ? | ✔ | ? | ◐ | ◐ | ◐ | ✖ | ✖ | ✖ | ✖ | ◐ | ✖ | ? | ✖ | ✖ | ✖ | ? |
| Netgear | Plus | all | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ | ✖ |

Notes: Aruba cable diagnostics are not issued in this release; NETGEAR `cablestatus` and Smart Managed/Plus cable testers are not used (web UI only or unverified). Instant On is cloud-managed.

## Standard MIB objects used (all vendors)

SNMPv2-MIB system group (`1.3.6.1.2.1.1.x`), IF-MIB ifTable/ifXTable (`1.3.6.1.2.1.2.2.1.*`, `1.3.6.1.2.1.31.1.1.1.*`),
EtherLike-MIB dot3StatsFCSErrors / DuplexStatus (`1.3.6.1.2.1.10.7.2.1.3/.19`), RMON etherStatsCRCAlignErrors,
ENTITY-MIB (`1.3.6.1.2.1.47.1.1.1.1.*`), ENTITY-SENSOR-MIB (`1.3.6.1.2.1.99.1.1.1.*`), BRIDGE-MIB (`1.3.6.1.2.1.17.1.4.1.2`,
`1.3.6.1.2.1.17.2.15.1.3`, `1.3.6.1.2.1.17.4.3.1.*`), Q-BRIDGE-MIB (`1.3.6.1.2.1.17.7.1.*`), IP-MIB ARP (`1.3.6.1.2.1.4.22.1.2`,
`1.3.6.1.2.1.4.35.1.4`), LLDP-MIB (`1.0.8802.1.1.2.1.*`), POWER-ETHERNET-MIB (`1.3.6.1.2.1.105.1.*`).
Sources: RFC 3418, RFC 2863, RFC 3635, RFC 2819, RFC 6933, RFC 3433, RFC 4188, RFC 4363, RFC 4293, IEEE 802.1AB, RFC 3621.

## Huawei

* Identification: sysObjectID under `1.3.6.1.4.1.2011.`
* HUAWEI-ENTITY-EXTENT-MIB: hwEntityCpuUsage `1.3.6.1.4.1.2011.5.25.31.1.1.1.1.5`, hwEntityMemUsage `.7`, hwEntityTemperature `.11`
* Commands: `display interface brief`, `display interface <if>`, `display vlan`, `display port vlan`, `display mac-address`, `display arp`,
  `display lldp neighbor brief`, `display version`, `display device`, `display esn`, `display cpu-usage`, `display memory-usage`, `display fan`,
  `display power`, `display temperature all`, `display logbuffer`, `display stp brief`, `display eth-trunk`, `display poe power`,
  `display transceiver [interface <if>] verbose`, `virtual-cable-test` (interface view, answers the `[Y/N]` prompt only after confirmation),
  `display current-configuration`, `display saved-configuration`.
* Sources: Huawei S Series Switch Command Reference; HUAWEI-ENTITY-EXTENT-MIB.

## Cisco

* Identification: `1.3.6.1.4.1.9.`
* CISCO-MEMORY-POOL-MIB used/free `1.3.6.1.4.1.9.9.48.1.1.1.5/.6`; CISCO-PROCESS-MIB CPU; CISCO-ENVMON-MIB temperature/fan/supply
  `1.3.6.1.4.1.9.9.13.1.3.1.3`, `.4.1.3`, `.5.1.3`; CISCO-CDP-MIB cache `1.3.6.1.4.1.9.9.23.1.2.1.1.4/.6/.7/.8`;
  CISCO-VTP-MIB `1.3.6.1.4.1.9.9.46.1.3.1.1.4`, trunk `1.3.6.1.4.1.9.9.46.1.6.1.1.4/.5/.14`; CISCO-VLAN-MEMBERSHIP-MIB `1.3.6.1.4.1.9.9.68.1.2.2.1.2`.
* Commands: `show interfaces status`, `show interfaces <if>`, `show vlan brief`, `show mac address-table [interface <if>]`,
  `show lldp neighbors detail`, `show cdp neighbors detail`, `show version`, `show inventory`, `show logging`, `show spanning-tree [summary]`,
  `show power inline`, `test cable-diagnostics tdr interface <if>`, `show cable-diagnostics tdr interface <if>`, `show running-config`, `show startup-config`.
* Sources: Cisco SNMP Object Navigator; Cisco IOS Interface and Hardware Component Command Reference.

## Aruba

* Identification: AOS-CX `1.3.6.1.4.1.47196.`, ArubaOS-Switch `1.3.6.1.4.1.11.2.3.7.11.` (CPU `1.3.6.1.4.1.11.2.14.11.5.1.9.6.1.0`).
* AOS-CX commands: `show interface brief`, `show interface <if>`, `show vlan`, `show mac-address-table`, `show arp`, `show lldp neighbor-info`,
  `show version`, `show system`, `show system resource-utilization`, `show environment fan`, `show events`, `show spanning-tree`, `show lacp interfaces`,
  `show power-over-ethernet`, `show interface transceiver detail`, `show running-config`.
* ArubaOS-Switch commands: `show interfaces brief`, `show interfaces <if>`, `show vlans`, `show vlans ports <if> detail`, `show mac-address`, `show arp`,
  `show lldp info remote-device`, `show version`, `show system`, `show cpu`, `show logging`, `show spanning-tree`, `show trunks`,
  `show power-over-ethernet brief`, `show interfaces transceiver detail`, `show running-config`.
* Cable diagnostics are **not issued** for Aruba in this release (marked *Not yet verified*).
* Sources: AOS-CX CLI Guide; ArubaOS-Switch Management and Configuration Guide.

## NETGEAR

* Identification: `1.3.6.1.4.1.4526.`
* Fully Managed commands: `show port all`, `show port <if>`, `show interface ethernet <if>`, `show vlan brief`, `show vlan port all`,
  `show mac-addr-table`, `show arp`, `show lldp remote-device all`, `show version`, `show process cpu`, `show environment`, `show logging buffered`,
  `show spanning-tree`, `show port-channel brief`, `show poe port all`, `show fiber-ports optics all`, `cablestatus <if>` (*Not yet verified*, confirmation required),
  `show running-config`. The session sends `enable` first.
* Sources: NETGEAR M4250/M4300/M4350 CLI Command Reference; Smart Managed / Plus user manuals.
