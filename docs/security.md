# Security design

## Credentials
* SNMP communities, SNMPv3 keys, SSH passwords/private keys, enable secrets, SMTP passwords, webhook URLs, bot tokens and AI API keys are encrypted with **Windows DPAPI** (`CryptProtectData`, machine scope, application-specific entropy) before they reach the database. On non-Windows developer machines an AES-256-GCM key file is used instead.
* Secrets are never shown again in the UI (fields are write-only), never written to logs, exports, reports, backups of configuration diffs, or AI prompts. `Redactor` removes secrets from configuration text and log messages (communities, `password`, `secret`, `key`, `cipher`, hashes).
* Because DPAPI is bound to the machine, credentials must be re-entered after restoring an application backup on another computer or after migrating databases.

## Access control (RBAC)
Users are identified by their Windows account. Roles: **Administrator, Network Engineer, Network Operator, Read-Only Viewer, Auditor** (matrix in Settings → Users & roles). The first account becomes Administrator; new accounts are Read-Only Viewer. Disabled accounts fall back to read-only.

## Read-only by default
The application starts in **Read-only** mode for everyone. Change mode must be enabled per session (top bar). In Change mode, every infrastructure-modifying action still requires: permission for the role, a preview of the exact commands, explicit confirmation, a configuration backup before the change, post-change verification and an optional automatic rollback. Disruptive cable tests require their own confirmation dialog describing the link interruption. Free-form terminal configuration commands require Change mode and confirmation and are audited.

## Audit log
Every change, disruptive test, credential/user/project administration action, export of configurations and SSH command is recorded with user, time, device, interface, previous/proposed configuration, result, approval and rollback result. Entries are chained with SHA-256 (`AuditChain`) and the database has triggers that reject UPDATE/DELETE of audit rows; Settings → Audit log verifies the chain.

## Data protection
* Data folder `%ProgramData%\NetEngineerPro` with ACLs restricted to Administrators, SYSTEM and the installing user.
* Configuration backups are stored encrypted. Application backups (`.nepbak`) are encrypted with AES-256-GCM using a password (PBKDF2-SHA256, 200 000 iterations) and include a SHA-256 manifest that is verified before restore.
* SSH host keys are trusted on first use and pinned; a changed key blocks the session and raises a warning.
* Discovery and active tests are restricted to the project's authorized ranges.

## AI assistant
The local engine runs entirely offline. An optional OpenAI-compatible provider receives only a redacted summary (no credentials, no configurations, no secrets) and its output is never executed.
