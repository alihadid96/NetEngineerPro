# NetEngineer Pro — Architecture

## 1. Technology choices and justification

| Concern | Choice | Why |
|---|---|---|
| Language / runtime | C# 13, **.NET 10 LTS** | Long-term support, first-class Windows integration (DPAPI, services, WPF), high performance async I/O for thousands of concurrent SNMP/SSH sessions. |
| Desktop UI | **WPF, MVVM** | Native Windows 10/11 desktop, hardware-accelerated rendering for front panels/topology/charts, RTL support for Arabic, no browser runtime required. UI is code-first (only theme dictionaries in XAML) so every page is unit-buildable and theme-aware through dynamic resources. |
| Persistence | **EF Core** + **SQLite** (default, WAL) / PostgreSQL / SQL Server | SQLite needs no server (offline-first, portable edition); PostgreSQL/SQL Server for multi-user/large deployments, selected in `appsettings.json`. |
| SNMP | **Lextm.SharpSnmpLib** | Mature MIT library with v1/v2c/v3 (USM auth/priv), GETBULK walks. |
| SSH | **SSH.NET** | MIT, interactive shell streams (pager handling, `[Y/N]` prompts), host key callbacks for TOFU verification. |
| Logging | **Serilog** (rolling files) | Structured logs; secrets are redacted before logging. |
| Background work | **Windows service** (`Microsoft.Extensions.Hosting.WindowsServices`) | Monitoring continues when nobody is logged on; heartbeat stored in the database. |
| Reports | QuestPDF (PDF), ClosedXML (XLSX), built-in HTML/CSV/SVG | All offline. |
| Installer | **WiX Toolset 5** MSI + portable ZIP | Per-machine install, service registration, upgrades/repair/uninstall, silent install (`msiexec /qn`). |

## 2. Solution structure

```
src/
  NetEngineerPro.Core            models, enums, protocol abstractions (ISnmpTransport, ICliSession), standard OIDs,
                                 VendorAdapterBase (standard-MIB collector), utilities (counters, IP, diff), store interface
  NetEngineerPro.Vendors.Huawei  Huawei S / CloudEngine adapter (HUAWEI-ENTITY-EXTENT-MIB, VRP commands, virtual-cable-test)
  NetEngineerPro.Vendors.Cisco   Catalyst IOS/IOS-XE, Nexus, Cisco Business (CISCO-* MIBs, CDP, VTP, TDR)
  NetEngineerPro.Vendors.Aruba   AOS-CX, ArubaOS-Switch, Instant On
  NetEngineerPro.Vendors.Netgear Fully Managed (M4xxx), Smart Managed, Plus
  NetEngineerPro.Diagnostics     DiagnosticEngine (evidence rules), DiagnosePortWorkflow (14 steps), HealthScanner,
                                 AvailablePortsFinder, EndpointLocator, OuiRegistry
  NetEngineerPro.Monitoring      DeviceConnector, PollingEngine, AlarmEngine, ConfigBackupService, ChangeService, MonitoringScheduler
  NetEngineerPro.Discovery       range/CIDR/CSV discovery, vendor identification, registration
  NetEngineerPro.Topology        LLDP/CDP topology builder, layout, PathFinder
  NetEngineerPro.Reporting       report builder (21 kinds), HTML/CSV/SVG renderers, health score
  NetEngineerPro.Security        DPAPI / AES-GCM protectors, RBAC policy, current user, redactor
  NetEngineerPro.AI              local assistant (evidence-based) + optional OpenAI-compatible provider (redacted)
  NetEngineerPro.Simulation      simulated multi-vendor network (SNMP agent + vendor CLI) for demo/tests
  NetEngineerPro.Database        EF Core context, store implementation, append-only audit triggers, SQLite backup/integrity
  NetEngineerPro.Infrastructure  SharpSnmp/SSH.NET transports, paths/config, notifications, PDF/XLSX, app backup, DI composition
  NetEngineerPro.WindowsService  NetEngineerPro.Service.exe (service "NetEngineerPro")
  NetEngineerPro.UI              NetEngineerPro.exe (WPF shell, 31 modules, dialogs, smoke runner)
tests/NetEngineerPro.Tests       parsers, scenarios (simulated network), utilities, features, database
installer/                       WiX MSI
```

Dependencies point inwards: vendor adapters, diagnostics and monitoring depend only on Core; Infrastructure wires concrete
transports and storage; UI and Service depend on Infrastructure.

## 3. Data model (ERD)

```
NetworkProject 1─* Site
NetworkProject 1─* CredentialProfile (secrets: DPAPI byte[])
NetworkProject 1─* Device ─* Port ─* PortSample (time series)
                         │        ─* PortEvent (link up/down, flaps, errors)
                         │        ─* CableTestResult ─* CablePair
                         ├─* DeviceSample (CPU, memory, temperature, response time)
                         ├─* MacEntry / ArpEntry / NeighborLink / Vlan
                         ├─* ConfigBackup (encrypted content, SHA-256)
                         └─* Alarm (correlated via ParentAlarmId)
NetworkProject 1─* FaultRecord (health-scan results)
AuditEntry (append-only, SHA-256 hash chain)     AppUser (Windows account → role)     Setting (key/value JSON)
```

Every record carries `DataOrigin` (Live / Simulated / Imported) so simulated data can never be mixed into production reports.

## 4. Vendor adapter interface

`IVendorAdapter` (Core/Vendors/Abstractions.cs): `Detect(sysObjectID, sysDescr)`, `CollectAsync(ctx, scope)`,
`GetCableTestSupport`, `RunCableTestAsync` / `ParseCableTest`, `ReadPortDetailAsync` / `ParsePortDetail` (err-disable, port
security, logs, transceiver DOM), `CommandLibrary`, change planners (`PlanPortAdminState`, `PlanPortDescription`, `PlanPoeRestart`)
that return a previewable `ChangePlan` with verification and rollback steps, `ConfigBackupSteps` / `ExtractConfiguration`, and
`Compatibility` entries (capability → Fully / Partially / Not supported / Not yet verified, `HardwareVerified=false` by default).

`VendorAdapterBase` implements collection through standard MIBs (IF-MIB, EtherLike, ENTITY-MIB/ENTITY-SENSOR, BRIDGE/Q-BRIDGE,
LLDP, POWER-ETHERNET, IP-MIB) and lets each vendor add its documented private MIBs and CLI fallbacks.

## 5. Network communication

* SNMP v3 (authPriv recommended) or v1/v2c; GETBULK walks; per-device timeout/retries; v3 report PDUs classified into
  authentication/unknown-user/privacy errors for clear UI messages.
* SSH: read-only `show`/`display` commands for detail, logs, DOM and backups; host keys trusted on first use and then pinned
  (a changed key blocks the session). Change plans run only after preview + confirmation in Change mode.
* Polling scheduler: availability 30 s, interfaces 60 s, health 5 min, MAC 5 min, VLAN/topology 15 min, backups daily — scaled up
  automatically for large networks; bounded concurrency (default 16); counters computed with wraparound/reset detection.
* Discovery and active tests are restricted to the project's authorized ranges.

## 6. Diagnostic engine

Evidence (`PortEvidence`): admin/oper state, speed/duplex, counters per minute, flaps, cable test pairs/distances, DOM values with
the transceiver's own thresholds, PoE status, err-disable/port-security, neighbor and MAC history, remote-end state, and manual
swap-test answers. Rules produce `Diagnosis` items with a **ProblemType**, **Severity** and **Confidence** category
(Confirmed / Highly probable / Possible / Insufficient information / Unknown) — no invented percentages. Key rules:

* Never-connected or administratively unused ports are informational, not faults.
* Open/short pair at a distance → cable fault *highly probable*, recommendation to replace/re-terminate at the reported distance.
* "Suspected faulty switch port" is *Possible* only when the remote end is up and local evidence contradicts a cable problem;
  *Confirmed* only with known-good cable and endpoint swap evidence.
* Optical: assessments against DOM thresholds; "no light" vs "low signal" vs healthy.

Diagnose Port runs 14 steps (identity, admin state, link, speed/duplex, errors, flaps, CLI detail, PoE, optics, neighbors/MAC,
remote end, cable-test capability, active cable test **only after confirmation**, conclusion) and produces an exportable report.

## 7. UI design

Shell: collapsible sidebar with 31 modules (implemented, *partially implemented* or *planned* badges), project selector, global
search, Read-only/Change mode toggle, English/Arabic (RTL) and light/dark themes, tabbed pages, simulation banner, alarm pop-ups.
Front panel: generic layout by port numbering (odd/even rows, uplink/SFP slots), each port shows colour **and** symbol (accessible
to colour-blind users), tooltip summary, click for details, right-click for actions.
