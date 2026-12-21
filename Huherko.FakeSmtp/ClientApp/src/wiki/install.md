# Installation and configuration

This page covers installing Huherko FakeSMTP (Windows MSI, zip package, source and Docker), the first start, the data directory, the command-line commands and all configuration sources. Details for maintainers are in the repository files `docs/installation.md`, `docs/windows-deployment.md`, `docs/msi-installer.md` and `docs/configuration-overview.md`.

## Ways to install

| Way | When to use |
| --- | --- |
| MSI installer `HuherkoFakeSMTP-<version>-x64.msi` | recommended on Windows; wizard or silent install (Intune, GPO, SCCM) |
| Zip package `huherko-fakesmtp-win-x64-<version>.zip` | Windows, with the PowerShell script `install-service.ps1` |
| From source | development, Linux; needs .NET SDK 11 and Node.js |
| Docker | the upstream images build, but multi-user mode was not tested in them |

Both Windows packages are self-contained: they carry their own .NET 11 runtime. They need Windows 10 1809 or Windows Server 2019 or newer (64-bit), administrator rights and **PowerShell 7.4 or newer** (`pwsh.exe`; Windows PowerShell 5.1 is not supported). Each release ships with a `.sha256` file; compare it with `Get-FileHash`.

What an installation creates:

| Item | Value |
| --- | --- |
| Program | `C:\Program Files\HuherkoFakeSMTP` |
| Service | `HuherkoFakeSMTP`, automatic start, restart after failure |
| Service account | virtual account `NT SERVICE\HuherkoFakeSMTP` (LocalSystem is refused) |
| Data | `C:\ProgramData\HuherkoFakeSMTP` |
| Web panel | `http://127.0.0.1:5000` (this computer only) |
| SMTP | port 25 |
| IMAP, POP3 | **off** unless enabled (ports 143 and 110) |
| Firewall | rule group `HuherkoFakeSMTP`, one rule per port, only for this program, remote addresses `LocalSubnet` by default, Domain and Private profiles; `Any` is refused |
| First administrator | login `admin` (fixed), the password you give |

## MSI wizard

1. **Welcome.**
2. **Required components**: a list with OK or MISSING and links (Windows version, administrator rights, PowerShell 7.4+, free ports, no foreign service). **Next** stays blocked while something is missing; **Check again** re-tests.
3. **Licence** (the BSD 3-Clause licence of the smtp4dev project the product is based on).
4. **Installation directory.**
5. **Protocols and ports**: the SMTP port; IMAP and POP3 are off and enabled with a checkbox, which activates the port field. A note warns about passwords without TLS.
6. **Network and firewall**: listen address (empty = all interfaces), web panel address (empty = `http://127.0.0.1:5000`), allowed remote addresses (default `LocalSubnet`).
7. **TLS certificate** (optional): tick "Use a TLS certificate from a PFX file", choose the file (Browse), type its password and pick the SMTP TLS mode (STARTTLS recommended, or TLS from the first byte). **Next** checks the file at once.
8. **Administrator**: the login `admin` is shown read-only; give the password twice. You may untick "Create the administrator now" and create one later on the setup page.
9. **Summary**, **Ready to install**, progress and finish with the panel address.

Every Next validates the values and lists problems. On an upgrade only requirements and "Ready to upgrade" are shown; settings, accounts and messages stay.

## Silent installation

```
msiexec /i HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart /l*v "%TEMP%\HuherkoFakeSMTP-install.log" ADMIN_PASSWORD="<password>" SMTP_PORT=25 FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8
```

A property that is not given means "no change": the default on first installation, the previous value on upgrade or repair. All values are validated before anything changes; a wrong value ends the installation with code 1603 and error `FAKESMTP-25010`.

### MSI properties

| Property | Values | Default (first install) | Description |
| --- | --- | --- | --- |
| `INSTALLDIR` | path | `C:\Program Files\HuherkoFakeSMTP\` | program directory |
| `DATADIR` | path | `C:\ProgramData\HuherkoFakeSMTP` | database, settings, keys; not inside INSTALLDIR |
| `SERVICE_ACCOUNT` | `Virtual`, `LocalService`, `NetworkService`, `NT SERVICE\...`, gMSA `DOMAIN\account$` | `Virtual` | LocalSystem and accounts with a password are refused |
| `SMTP_PORT` | 1-65535 | 25 | SMTP port |
| `ENABLE_IMAP`, `IMAP_PORT` | `1`/`0`, port | off, 143 | giving a port also enables IMAP |
| `ENABLE_POP3`, `POP3_PORT` | `1`/`0`, port | off, 110 | the same for POP3 |
| `LISTEN_ADDRESS` | IP | all | listen address of SMTP, IMAP, POP3 |
| `WEB_URLS` | `http(s)://host:port`, several with `;` | `http://127.0.0.1:5000` | panel addresses; remote `http` sends passwords in clear text |
| `FIREWALL_REMOTE_ADDRESSES` | `LocalSubnet`, `Intranet`, IP, CIDR, range; comma-separated | `LocalSubnet` | `Any`, `Internet`, `0.0.0.0/0` are refused |
| `FIREWALL_PROFILES` | `Domain`, `Private`, `Public` | `Domain,Private` | rule profiles |
| `SKIP_FIREWALL` | `1` | rules managed | do not create firewall rules |
| `ADMIN_USER` | ignored | `admin` (fixed) | a given value is ignored and the log says so |
| `ADMIN_PASSWORD` | password meeting the policy | none | first administrator; hidden property (asterisks in the log), passed to the program only through standard input; skipped when an administrator exists. Without it no administrator is created: use the setup page afterwards. |
| `TLS_PFX_FILE`, `TLS_PFX_PASSWORD` | file path, password | none | certificate imported into the computer store `LocalMachine\My`; password is a hidden property; a password without a file is an error; on upgrade empty = unchanged |
| `TLS_MODE` | `StartTls`, `ImplicitTls`, `None` | `StartTls` with a PFX | SMTP TLS mode; `None` turns TLS off for SMTP and POP3 |
| `WEB_HTTPS`, `WEB_HTTPS_REDIRECT` | `1`/`0` | on at first install with a PFX | HTTPS for the panel (adds `https://<host>:443`, the standard HTTPS port, to the panel addresses) and the redirect from http |
| `START_SERVICE` | `1`/`0` | 1 | start after install |
| `SKIP_PORT_CHECK` | `1` | checking | skip the free-port check |
| `PWSH_PATH` | path | searched | PowerShell 7 in a non-standard place |
| `REMOVE_DATA` | `1` | data stays | uninstall only: also delete the data directory (irreversible) |

The password policy of the first administrator: 12 to 256 characters, no trivial passwords or sequences, login not contained. Set a temporary password and change it after the first sign-in, because the command line may be stored by your distribution tool (Intune, for example).

### Exit codes

| msiexec code | Meaning |
| --- | --- |
| 0 | success |
| 1602 | cancelled in the wizard |
| 1603 | installation error; the cause is `FAKESMTP-250xx` in the MSI log and the Application event log |
| 1618 | another installation is running |
| 1638 | another version is already installed (for example a newer one) |

Important error codes: `25002` PowerShell 7.4+ missing, `25003` Windows too old or 32-bit, `25004` not an administrator, `25005` a port is taken (free it, choose another with `SMTP_PORT`, or `SKIP_PORT_CHECK=1`), `25006` a service from another directory exists, `25010` wrong property value, `25011` password does not meet the policy, `25013` PFX unusable (wrong password, no private key, expired, wrong purpose), `25020` to `25024` install script errors (see the log). A failed first installation is rolled back; data stays.

### Upgrade, repair, uninstall

- **Upgrade**: run the newer MSI; data, accounts, messages and settings stay. Properties given on upgrade change the matching settings. An older MSI cannot be installed over a newer one.
- **Uninstall**: `msiexec /x HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart` removes the service, firewall rules and program; data stays. Add `REMOVE_DATA=1` to delete data.
- **From the zip package**: install the MSI into the same directory; the MSI takes over the service.

Intune (Win32 app, with PowerShell as a dependency), Group Policy and Configuration Manager instructions are in `docs/msi-installer.md`.

## Zip package and scripts

```
Expand-Archive .\huherko-fakesmtp-win-x64-<version>.zip -DestinationPath .\HuherkoFakeSMTP
cd .\HuherkoFakeSMTP
Get-ChildItem -Recurse | Unblock-File
.\install-service.ps1
```

`install-service.ps1` asks for the administrator password without echo. Parameters include `-AdminCredential`, `-SmtpPort`, `-EnableImap`, `-ImapPort`, `-DisableImap`, `-EnablePop3`, `-Pop3Port`, `-DisablePop3`, `-BindAddress`, `-WebUrls`, `-FirewallRemoteAddress`, `-FirewallProfile`, `-TlsCertificatePath`, `-TlsMode`, `-WebHttps`, `-WebHttpsRedirect`. Maintenance scripts live in `deploy` inside the program directory:

| Task | Command |
| --- | --- |
| After changing listeners or ports | `update-firewall-rules.ps1` (`-WhatIf` previews) |
| Check the installation | `verify-installation.ps1` (exit code 1 on FAIL) |
| Update | run `install-service.ps1` from the new package |
| Uninstall | `uninstall-service.ps1` (`-RemoveData` with confirmation) |

## Data directory

Default `%APPDATA%\HuherkoFakeSMTP` on Windows when started by hand and `~/.config/HuherkoFakeSMTP` on Linux; `--baseappdatapath=<directory>` changes it. The Windows service uses `C:\ProgramData\HuherkoFakeSMTP`.

| Item | Content |
| --- | --- |
| `database.db` | messages, accounts (hashed passwords), rules, listeners, audit |
| `appsettings.json` | settings saved from the panel |
| `bootstrap-token.txt` | one-time token for creating the first administrator, present only while there is none |
| `tls\` | an uploaded certificate (contains a private key) |
| `exports\` | export files, deleted after the retention time |

Back up by stopping the service and copying the directory.

## Command-line commands

| Command | Action |
| --- | --- |
| `--bootstrap-admin --admin-user <login>` | create the first administrator (password from standard input) and exit |
| `--reset-admin-password --admin-user <login>` | recover administrator access (password from standard input) |
| `--deployment-info` | print JSON with listeners, panel URLs, bootstrap state and relay (no secrets) |
| `--service` | run as a Windows service |
| `--baseappdatapath=<dir>` | data directory |
| `--help` | the full list of options |

## Configuration sources

From lowest to highest priority:

1. `appsettings.json` next to the program (defaults).
2. `appsettings.json` in the data directory: what the Settings dialog saves.
3. Environment variables `ServerOptions__<Name>`, `RelayOptions__<Name>`.
4. Command-line arguments such as `--smtpport=2525`.

A value from 3 or 4 is locked in the Settings dialog. `--locksettings` makes the dialog read-only; `--nousersettings` ignores file 2 and blocks saving.

### Secure defaults of this fork

| Setting | Upstream | Fork |
| --- | --- | --- |
| Web and API sign-in | optional | always required |
| Panel address | `http://localhost:5000` | `http://127.0.0.1:5000` |
| `RelayOptions.Enabled` | relay works once a server is set | `false` |
| `MaxMessageSize` | no limit | 50 MB (`0` = no limit) |
| `MaxConnections` | no limit | 100 per listener (`0` = no limit) |
| `MaxRecipientsPerMessage` | no limit | 100 (`0` = no limit) |
| `HstsMaxAgeSeconds` | not sent | 15552000, HTTPS only (`0` = off) |
| `NumberOfMessagesToKeep` | 100 (silent deletes) | `0` (no limit) |
| IMAP and POP3 anonymous login | any login accepted | refused (`ImapAllowAnonymous`, `Pop3AllowAnonymous` are false) |
| `Pop3DeleteEnabled` | always | false |
| HTML sanitising | in the browser, anyone can switch off | on the server, only administrators can switch off |
| `AuditRetentionDays` | none | 365 |

Unchanged on purpose because this is a mail-capturing server: SMTP accepts mail without authentication, and the listeners bind all interfaces. Protect the network with the firewall and TLS listeners.

### Main options

| Option | Command line | Meaning |
| --- | --- | --- |
| `Urls` | `--urls=` | panel addresses |
| `Port`, `BindAddress`, `AllowRemoteConnections`, `DisableIPv6`, `TlsMode` | `--smtpport=`, `--bindaddress=`, `--allowremoteconnections`, `--disableipv6`, `--tlsmode=` | default SMTP listener |
| `ImapPort` | `--imapport=` | default IMAP listener (empty = off) |
| `Pop3Port`, `Pop3TlsMode`, `Pop3SecureConnectionRequired` | `--pop3port=`, `--pop3tlsmode=`, `--pop3secureconnectionrequired` | default POP3 listener |
| `TlsCertificate`, `TlsCertificatePrivateKey`, `TlsCertificateStoreThumbprint` | `--tlscertificate=` and so on | certificate for all TLS listeners |
| `ImapAllowAnonymous`, `Pop3AllowAnonymous`, `Pop3DeleteEnabled` | `--imapallowanonymous`, `--pop3allowanonymous`, `--pop3deleteenabled` | configuration only, deliberately not in the panel |
| `MaxMessageSize` | `--maxmessagesize=` | bytes |
| `MaxConnections` | `--maxconnections=` | per listener |
| `MaxRecipientsPerMessage` | `--maxrecipients=` | per message |
| `HstsMaxAgeSeconds` | `--hstsmaxage=` | seconds |
| `NumberOfMessagesToKeep`, `MessageRetentionDays`, `AuditRetentionDays` and more | `--messagestokeep=`, `--messageretentiondays=`, `--auditretentiondays=` | see Retention in the Administrator guide |
| `ExportRetentionHours`, `ExportMaxMessages`, `ExportMaxConcurrentJobs` | none | export limits (24, 100000, 2) |
| `DisableMessageSanitisation` | `--disablemessagesanitisation` | effective for administrators only |
| `RequireApiTokenForExternalClients` | none (`ServerOptions__RequireApiTokenForExternalClients`) | default `true`: outside the web panel the API accepts only API tokens; set `false` only for migrating old scripts that use a session cookie (ADR-083) |
| `LockSettings` | `--locksettings` | read-only Settings dialog |
| `RelayOptions:Enabled` | `--relayenabled` | consent for any sending to the outside |
| `RelayOptions:SmtpServer` and related | `--relaysmtpserver=` and so on | legacy: copied once into rules that have no server, then ignored; set the server in each relay rule |
| `Entra:Tenants:N:TenantId`, `Entra:Tenants:N:ClientSecret` | environment variables `Entra__Tenants__N__TenantId`, `Entra__Tenants__N__ClientSecret` | optional client secret of the Entra tenant with that Tenant ID (N = 0, 1, 2, ...); the former `Entra__ClientSecret` applies to the first tenant |
| `ClientOptions` (`PageSize`, `AutoViewNewMessages`, `DarkMode`, `InvertPreviewInDarkMode`) | none | defaults for new browsers |

## Building from source

```
dotnet build Huherko.FakeSmtp -c Release
cd Huherko.FakeSmtp && dotnet bin/Release/net11.0/Huherko.FakeSmtp.dll
```

The build also builds the web client (npm install and a Vite build). Start the program from the `Huherko.FakeSmtp` folder so that it finds `wwwroot`. For development use `--urls=http://localhost:5000 --smtpport=2525 --imapport=1143`.

## Docker

`Dockerfile.linux`, `Dockerfile.linux.arm64` (base `mcr.microsoft.com/dotnet/aspnet:11.0`) and `Dockerfile.windows.ltsc2025`. The Linux images run as the unprivileged `app` user on ports 8080 (web), 2525 (SMTP), 1143 (IMAP) and 1110 (POP3); the data directory is `/fakesmtp/HuherkoFakeSMTP`. Use a volume for it, create the administrator with `docker run -i ... --bootstrap-admin` (password on standard input) and put the panel behind a reverse proxy with TLS. Not tested as a multi-user deployment.

## Known limitations

The complete list is in `docs/limitations.md`. Highlights: no multi-factor authentication; one TLS certificate for all listeners; the firewall does not follow listener changes by itself; the Windows desktop app, the text UI (`--tui`) and Docker were not tested in multi-user mode; Outlook compatibility of PST export is not verified.
