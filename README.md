# <img src='Huherko.FakeSmtp/ClientApp/public/logo.svg' alt='Huherko FakeSMTP'/>

**Huherko FakeSMTP: a controlled mail sink for testing, with user accounts and access rules.**

Huherko FakeSMTP receives mail sent by the applications you test (SMTP) and shows it in the browser, over IMAP,
POP3 and the REST API. Nothing leaves the server until an administrator explicitly allows it. Unlike ordinary
"fake SMTP servers", one server can serve many teams: every user sees only the messages the administrator has
given them access to.

## Features

| Area | What you get |
|---|---|
| **Sign-in and accounts** | panel sign-in (`HttpOnly`, `SameSite=Strict` cookie), password policy, lockout after failed attempts, sign-out that invalidates the session, first administrator created from the CLI or the `/setup` page with a one-time token |
| **Roles** | `Administrator` (everything) and `User` (only messages in their own scope); marking as read and deleting only with a permission granted by the administrator |
| **Access rules (ACL)** | a user's message scope is built from rules: recipient, sender, sender domain (envelope and header), client IP address (CIDR too), SMTP listener; AND/OR rule groups; preview of the effect before saving |
| **The same control everywhere** | rules apply in the web panel, REST API, IMAP, POP3 and live notifications (SignalR); a message outside the scope looks as if it did not exist |
| **API tokens** | `Authorization: Bearer fakesmtp_…` for automation and CI; a token acts on behalf of its owner, with an expiry date and revocation |
| **Listeners** | default SMTP/IMAP/POP3 ports and additional listeners (another port, address, TLS) managed from the panel, with conflict checks and rollback |
| **Relay** | sending outside (relay, reply, new message, forwarding) is **off** by default; only an administrator turns it on, and what leaves and where it goes is decided solely by the administrator's relay rules (without rules nothing leaves) |
| **Safe HTML preview** | message HTML is sanitized with an allow-list and shown in an isolated frame with CSP; raw HTML only for the administrator |
| **Audit** | an append-only log of security and administration events (sign-ins, accounts, rules, settings, tokens) with CSV export and retention |
| **Diagnostics** | state of listeners, database and settings in the administrator panel |
| **Windows installation** | the `huherko-fakesmtp-win-x64` package, an MSI installer and PowerShell 7+ scripts: the `HuherkoFakeSMTP` service on a virtual account, directory ACLs, firewall rules only for the ports in use, verification, update and uninstall |

Base features kept: multiple mailboxes with assignment rules, MIME view, HTML compatibility report, SMTP session
log, TLS (STARTTLS and implicit, automatic certificate), scripts that simulate errors, dark mode, Swagger
(`/api`) and a terminal mode (TUI).

## Downloads

Installers are published in [GitHub Releases](https://github.com/traczpol-ai/huherko-fakesmtp/releases):

- [Latest release](https://github.com/traczpol-ai/huherko-fakesmtp/releases/latest): Windows x64 MSI installer (`HuherkoFakeSMTP-<version>-x64.msi`) and a self-contained ZIP package (`huherko-fakesmtp-win-x64-<version>.zip`), each with a `.sha256` checksum file.
- [All releases](https://github.com/traczpol-ai/huherko-fakesmtp/releases): every published version.
- [CHANGELOG.md](CHANGELOG.md): what changed in each version.

## Quick start

Install as a Windows service (PowerShell 7+ as administrator, from the unpacked package):

```powershell
Expand-Archive .\huherko-fakesmtp-win-x64-*.zip -DestinationPath .\HuherkoFakeSMTP; cd .\HuherkoFakeSMTP
.\deploy\install-service.ps1
```

Run from source (.NET SDK 11, Node.js):

```bash
dotnet build Huherko.FakeSmtp -c Release
cd Huherko.FakeSmtp && dotnet bin/Release/net11.0/Huherko.FakeSmtp.dll
printf '%s\n%s\n' "$PASSWORD" "$PASSWORD" | dotnet bin/Release/net11.0/Huherko.FakeSmtp.dll --bootstrap-admin --admin-user admin
```

By default the panel listens on `http://127.0.0.1:5000` and SMTP on port 25. On Windows the service keeps its data
in `C:\ProgramData\HuherkoFakeSMTP` and the program in `C:\Program Files\HuherkoFakeSMTP`.

## Documentation

Everything is in English, start at [docs/README.md](docs/README.md).

- [Installation and first start](docs/installation.md)
- [Configuration overview](docs/configuration-overview.md)
- [Roles, users and ACL rules](docs/roles-and-acl.md)
- [Listeners](docs/listeners.md)
- [Relay and sending](docs/relay.md)
- [Audit, retention and diagnostics](docs/audit.md)
- [Windows deployment](docs/windows-deployment.md), [MSI installer](docs/msi-installer.md) and [manual test on Windows](docs/windows-manual-test.md)
- [Known limitations](docs/limitations.md) and [security report](docs/security-report.md)

The reference for the settings inherited from the base project (full list of settings, TLS, API, TUI) is also in
[docs/](docs/README.md), and design decisions and the work history are in [docs/customization/](docs/customization/).

## License and origin

Huherko FakeSMTP is based on the open source project smtp4dev and is distributed under the BSD 3-Clause license.
The full license text with the notice "Copyright (c) 2009-2018, smtp4dev project contributors" is in
[LICENSE.md](LICENSE.md), in every package and in the "About" window. The authors of smtp4dev are not responsible
for this version and do not endorse it.

**Support the upstream project.** Without smtp4dev and the work of its authors Huherko FakeSMTP would not exist. If
you find this program useful, please consider supporting the author of smtp4dev:
[Patreon](https://www.patreon.com/bePatron?u=38204828) or [PayPal](https://www.paypal.me/rnwood).

The libraries in `smtpserver/` and `imapserver/` have their own licenses (`smtpserver/LICENSE.md`,
`imapserver/New.LumiSoft.Net/license.txt`).
