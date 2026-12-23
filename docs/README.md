# Huherko FakeSMTP: documentation

Huherko FakeSMTP is a multi-user mail sink for testing with access control: user accounts, roles, message access
rules (ACL) enforced in the web UI/API, IMAP, POP3 and SignalR, API tokens, dynamic listeners, relay control, safe
HTML rendering, an audit log and deployment as a Windows service (`HuherkoFakeSMTP`, file `Huherko.FakeSmtp.exe`).

License and origin: the program is based on the smtp4dev project (BSD 3-Clause license, full text in
[`LICENSE.md`](../LICENSE.md), included in every package). The authors of smtp4dev are not responsible for this
version and do not endorse it.

## Guides

| Document | For whom | Contents |
|---|---|---|
| [Installation and first start](installation.md) | administrator | requirements, running, first administrator, data directory, update |
| [Configuration overview](configuration-overview.md) | administrator | setting sources, safe defaults, the most important options, CLI and environment variables |
| [Roles, users and ACL rules](roles-and-acl.md) | administrator, user | role model, permissions, rule types, matching semantics, IMAP/POP3 |
| [Listeners](listeners.md) | administrator | default and additional SMTP/IMAP/POP3 listeners, TLS, rollback |
| [TLS certificate in the panel](tls-certificate.md) | administrator | certificate view, replacing the PFX file from the web UI, source order, API |
| [Relay and sending](relay.md) | administrator | consent flag, relay rules (sender, recipient, sending server IP and name, target server), how to enable |
| [Sending through the API, import, multi-select, dark mode](api-send-import-bulk.md) | administrator, user, automation | custom headers and raw EML in the API, import into a folder, bulk delete and relay, preview colours |
| [Audit, retention and diagnostics](audit.md) | administrator | audit log, message and audit retention, diagnostics |
| [Log files for Wazuh and other systems](log-files.md) | administrator | writing all logs to files, formats, Wazuh rules, Splunk, Elastic, Graylog, Loki, Sentinel, QRadar |
| [Windows deployment (PowerShell 7+)](windows-deployment.md) | administrator | service, service account, firewall, verification, update |
| [MSI installer](msi-installer.md) | administrator, MDM | wizard, silent install (Intune, GPO, SCCM), properties, error codes, update, signing |
| [Manual test on Windows](windows-manual-test.md) | administrator, tester | steps and expected results on a real Windows (O6) |
| [Known limitations](limitations.md) | everyone | what the fork deliberately does not do, or does not do yet |
| [Security report](security-report.md) | owner, auditor | upstream gaps and their state, threat model, tests, open items |

## Reference inherited from the base project

- [Configuration](Configuration.md): settings files, environment variables and command line
- [Configuring Clients](Configuring-Clients.md): how to configure applications to send mail to Huherko FakeSMTP
- [SMTP TLS/SSL](TLS-SSL-for-SMTP.md)
- [HTTPS for the web interface](HTTPS-TLS-SSL-for-the-web-interface.md)
- [API](API.md): REST API (Swagger at `/api`)
- [TUI mode](TUI.md) and [TUI implementation notes](TUI-Terminal.Gui.md)

Project documents (decisions, stage history, gap analysis) are in `docs/customization/`:
`ARCHITECTURE-DECISIONS.md` (ADR-001…), `PROJECT-STATE.md`, `GAP-ANALYSIS.md`, `BASELINE.md`, `UPSTREAM-STRATEGY.md`.
- [REST API: browsing messages](api-messages.md)
- [Microsoft Entra ID sign-in](entra-id.md)
- [Passkeys (WebAuthn) for local accounts](passkeys.md)
- [Exporting messages](export.md)
- [Export release report](release-report-export.md)
- [API browser and wiki](api-browser-wiki.md)
- [Instance branding (name and logo)](branding.md)
- [Multi-user release report](release-report-multiuser.md)
