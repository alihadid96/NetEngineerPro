# User and administrator guide

## Installation
* **MSI (recommended):** run `NetEngineerPro-Setup-<version>-x64.msi`. It installs the application to *Program Files\NetEngineer Pro*, creates Start-menu/desktop shortcuts and the **NetEngineer Pro Monitoring** Windows service (LocalSystem, delayed automatic start). The *Monitoring service* feature can be deselected. Silent install: `msiexec /i NetEngineerPro-Setup-<v>-x64.msi /qn`. Upgrades: install a newer MSI over the old one (settings and data are kept). Repair/uninstall: *Settings → Apps*. Uninstall keeps `%ProgramData%\NetEngineerPro` (delete it manually to remove all data).
* **Portable:** extract the ZIP and run `NetEngineerPro.exe`. Data is stored in `data\` next to the executable and monitoring runs while the application is open.
* The application is self-contained (no .NET installation required) and works offline.

## First start (setup wizard)
1. Project name and company · 2. Language · 3. Sites · 4. **Authorized management ranges** · 5. Credential profiles (SNMPv3 recommended, SSH for CLI diagnostics/backups) · 6. Credential test · 7. Discovery (ranges, CIDR, CSV/Excel import) · 8. Review discovered switches · 9. Monitoring options · 10. Start.
Choose **Open demo network** to explore with a clearly labelled simulated network (9 switches from all four vendors with realistic faults).

## Daily use
* **Dashboard** — health score, switches, ports, faults, alarms, PoE and top-utilization.
* **Port Monitor** — choose a switch; the front panel shows every port with colour + symbol. Hover for a summary, click for details (status, speed, VLAN, neighbor, endpoints, counters, PoE, optics, cable tests, history), right-click for actions (Diagnose, enable/disable, description, PoE restart, reserve, export, SSH).
* **Diagnose Port** — 14-step guided workflow. Active cable tests run only after you confirm the link interruption. Optional swap-test check boxes raise confidence. Export the report as PDF/XLSX/HTML/CSV.
* **Faults / Health Scan**, **Available Ports**, **MAC/IP Locator**, **Topology**, **Path Finder**, **Alarms** (acknowledge, assign, comment, maintenance windows), **Backups** (diff), **SSH**, **Toolbox**, **Reports**, **NetEngineer AI**.

## Administration
* Settings → Projects, Credentials (test SNMP), Monitoring intervals/retention, Diagnostic thresholds, Notifications (e-mail, Teams, Telegram, webhook + test), Users & roles, AI provider, Data & backup, Application health, Compatibility matrix, Audit log.
* Database: SQLite by default. To use PostgreSQL or SQL Server edit `%ProgramData%\NetEngineerPro\appsettings.json` (`DatabaseProvider`: `sqlite` | `postgresql` | `sqlserver`, `ConnectionString`) and restart the service and application.

## Backup and recovery
* Settings → Data & backup → **Create backup** (password-protected `.nepbak`). **Restore backup** verifies the file, stages it and applies it at the next start (the previous database is kept as a copy). Re-enter credential secrets when restoring on another computer.
* Configuration backups of switches run daily (configurable) and on demand.

## Troubleshooting
| Symptom | Check |
|---|---|
| Switch shows *Auth failed* | SNMPv3 user/auth/priv or community in the credential profile; ACLs on the switch allowing the NetEngineer Pro host. |
| *Unreachable* | Routing/firewall to UDP 161 and TCP 22; authorized ranges. |
| No MAC/endpoints on Cisco | Per-VLAN BRIDGE-MIB contexts: the adapter falls back to `show mac address-table` when SSH is configured. |
| No optical values | Use Fiber/SFP → *Read DOM* (SSH required). |
| Cable test unavailable | See Settings → Compatibility; unverified models never run tests. |
| Service not running | Settings → Application health; `services.msc`; logs in `%ProgramData%\NetEngineerPro\logs`. |
| SSH host key warning | The switch key changed (replacement/reinstall or interception). Verify it on the switch console; the pinned key is stored as setting `hostkey:<address>` — a UI to approve a new key is planned. |
