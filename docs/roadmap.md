# Roadmap, status and acceptance

## Implementation status (this release)

| Module | Status |
|---|---|
| Setup wizard, multi-project, demo network (simulated, labelled) | Implemented |
| Discovery (ranges/CIDR/hostnames, CSV/Excel import, manual), vendor identification | Implemented |
| Device management, Port Monitor with interactive front panel, port details/history | Implemented |
| Diagnostic engine, Diagnose Port (14 steps), cable/TDR tests with confirmation | Implemented (Huawei and Cisco tests; Aruba/NETGEAR not issued until verified) |
| Network Health Scan / Faults, Available Ports (+capacity), MAC/IP Locator | Implemented |
| Topology (LLDP/CDP confirmed, MAC inferred; drag, save layout, PNG/SVG), Path Finder | Implemented |
| Performance, PoE, Fiber/SFP (DOM on demand) | Implemented |
| Alarms (grouping, correlation, escalation, maintenance windows) and notifications | Implemented |
| Configuration backup + diff; port enable/disable, description, PoE restart with backup/verify/rollback | Implemented |
| SSH terminal (tabs, vendor command libraries, audit) and Toolbox | Implemented |
| Reports (21 kinds, PDF/XLSX/CSV/HTML), NetEngineer AI (local + optional provider) | Implemented |
| Settings, RBAC, audit log, application health, compatibility matrix, app backup/restore | Implemented |
| Windows service, MSI installer, portable edition | Implemented |
| VLAN, STP, LAG, Traffic, Inventory, Security, Firmware | **Partially implemented** (views and checks; changes/advanced features planned) |
| IPAM, Templates & bulk operations, Rack & cabling, Incidents | **Planned** (shown as planned in the UI; nothing simulated) |
| Configuration restore to switches, flow telemetry (sFlow/NetFlow/IPFIX), REST APIs | Planned |

## Phases
1. **Foundation** — architecture, database, credentials, discovery, SNMP/SSH, adapters, monitoring, front panel, diagnostics, demo. ✔
2. **Operations** — alarms, notifications, backups/diff, topology, locator, reports, AI, service, installer. ✔ (core)
3. **Configuration** — VLAN operations, templates, config restore, IPAM.
4. **Enterprise** — rack/cabling, incidents/ITSM, compliance policies, firmware baselines and staged upgrades, multi-user server mode.
5. **Scale & telemetry** — flow collectors, REST/streaming telemetry, distributed pollers.

## Automated acceptance checks (CI)
* Unit tests: parsers for all four vendors (interface detail, VCT/TDR output, MAC tables, transceivers), counter math (wrap/reset), IP tools, diff, redaction, RBAC, audit chain.
* Scenario tests against the simulated network: open pair at 23 m, short pair, suspected port (remote up), healthy test, CRC errors, flapping, PoE fault, missing VLAN, err-disabled port security, no-light uplink, weak optics, native VLAN mismatch, congestion, STP blocking, never-connected port classified as informational, available ports, endpoint location, topology, path finder, alarms, reports.
* Database tests on SQLite (EF store, append-only audit triggers, full scenarios, encrypted app backup/restore, DPAPI).
* UI smoke test: opens all 31 modules, runs Diagnose Port with auto-confirmation, asks the assistant, exports reports, Arabic and dark theme, screenshots.
* Installer test: silent MSI install, service running, uninstall removes service.

## Known limitations
* No family is hardware-verified yet; real-equipment validation is required before marking capabilities verified.
* Diagnostic texts and reports are in English; the UI shell is available in English and Arabic.
* Credentials must be re-entered after restoring on another computer (DPAPI machine binding).
* PDF export uses QuestPDF Community License (free below USD 1M annual revenue).
* Per-VLAN MAC tables on Cisco require SSH for the CLI fallback.
