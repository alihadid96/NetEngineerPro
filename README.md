# NetEngineer Pro

Professional Windows 10/11 application for **monitoring, diagnosing and managing network switches** from
**Huawei, Cisco, Aruba and NETGEAR** — interactive switch front panels, cable/port fault analysis with evidence-based
confidence, Diagnose Port (14-step workflow), Network Health Scan, Available Ports, MAC/IP locator, topology, alarms,
configuration backups, SSH with vendor command libraries, reports (PDF/XLSX/CSV/HTML) and an offline AI assistant.

> Built with C# / .NET 10 LTS / WPF (MVVM), EF Core (SQLite by default, PostgreSQL / SQL Server optional), SharpSnmpLib (SNMP v1/v2c/v3), SSH.NET, Serilog, a Windows service for background monitoring and a WiX MSI installer.

## Download

Every push to `main` is built, tested and packaged by GitHub Actions on Windows:

* **Releases** → `NetEngineerPro-Setup-<version>-x64.msi` (installs the app + the *NetEngineer Pro Monitoring* service) and
  `NetEngineerPro-Portable-<version>-x64.zip` (no installation, data next to the exe).
* **ci-screenshots** prerelease → screenshots of every module and sample reports from the latest smoke test.

## Safety principles

* Read-only monitoring by default. Configuration changes, PoE restarts and disruptive cable tests require **Change mode**, a role that permits them, an explicit preview/confirmation, and are written to a tamper-evident **audit log** (with automatic configuration backup and rollback for planned changes).
* A disconnected port is **never** classified as faulty by itself. "Confirmed" faulty switch port requires known-good cable and endpoint swap evidence.
* No fake live data: values that were not collected are shown as *N/A*. The demo network is **simulated**, uses the reserved 198.18.0.0/15 range and is labelled on every page.
* No invented vendor commands or OIDs: only standard MIBs and documented vendor MIBs/commands (see [docs/vendor-reference.md](docs/vendor-reference.md)). Capabilities not confirmed are marked *Not yet verified*; no family is marked hardware-verified until tested.
* Credentials are encrypted with Windows DPAPI and never logged, exported or sent to the AI provider.

## Documentation

| Document | Content |
|---|---|
| [docs/architecture.md](docs/architecture.md) | Architecture, technology justification, solution structure, data model (ERD), adapter interfaces, communication, diagnostic engine, UI design |
| [docs/vendor-reference.md](docs/vendor-reference.md) | Compatibility matrix, SNMP OIDs and CLI commands per vendor with sources |
| [docs/security.md](docs/security.md) | Credential storage, RBAC, audit log, read-only mode, redaction |
| [docs/user-guide.md](docs/user-guide.md) | Installation, first start, daily use, administration, backup/recovery, troubleshooting |
| [docs/roadmap.md](docs/roadmap.md) | Phases/milestones, implementation status per module, acceptance tests, known limitations |

## Build locally

```powershell
dotnet build NetEngineerPro.sln -c Release
dotnet test tests/NetEngineerPro.Tests
dotnet run --project src/NetEngineerPro.UI
```

Requires the .NET 10 SDK on Windows (the WPF UI, the service and the installer are Windows-only).
