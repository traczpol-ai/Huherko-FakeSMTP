# Configuration

## Settings sources (lowest priority first)

1. `appsettings.json` next to the program: default values (tightened in the fork, see below).
2. `appsettings.json` in the data directory: what the **Settings** panel saves (`POST /api/server`, Administrator only).
3. Environment variables `ServerOptions__<Name>`, `RelayOptions__<Name>`.
4. Command-line arguments (`--smtpport=2525`, `--relayenabled` ...).

`POST /api/server` changes only the settings that are in the request body; the others, and the state of the listeners when
`isRunning` is left out, stay as they are. The names are those of `GET /api/server`.

A setting supplied from (3) or (4) is locked in the panel. `--locksettings` locks the whole settings panel,
`--nousersettings` skips file (2) and also blocks saving (upstream ignored this flag, fixed in stage 10b).

The fork keeps part of its data in the database, not in files: accounts, ACL rules, additional listeners and the audit log. Retention is
configured in the settings (ADR-034).

## Secure fork defaults

| Setting | Upstream | Fork | Notes |
|---|---|---|---|
| Web/API/SignalR sign-in | off | **always required** | `WebAuthenticationRequired` is ignored |
| `Urls` (panel) | `http://localhost:5000` | `http://127.0.0.1:5000` | remote access: HTTPS or a reverse proxy |
| `RelayOptions.Enabled` | none (relay works once a server is entered) | `false` | see [Relay](relay.md) |
| `MaxMessageSize` | no limit | 50 MB (`52428800`) | `0` = no limit |
| `MaxConnections` | no limit | 100 per listener | `0` = no limit; extra clients get `421` |
| `MaxRecipientsPerMessage` | no limit | 100 | `0` = no limit; the extra recipient gets `452` |
| `ApiRateLimitPerMinute` | no limit | 1200 | API requests per minute and signed-in account (cookie or API token); over the limit: HTTP `429` with `Retry-After`; `0` = no limit |
| `ApiAnonymousRateLimitPerMinute` | no limit | 600 | API requests per minute and client address without an identity (sign-in, set-up); `0` = no limit |
| `HstsMaxAgeSeconds` | not sent | 15552000 (180 days) | sent on HTTPS requests only; `0` = off |
| `ContentSecurityPolicyMode` | none | `Enforce` | `Enforce`, `ReportOnly` or `Off`; see [panel-csp.md](panel-csp.md) |
| `NumberOfMessagesToKeep` | 100 (silently deletes older ones) | `0` = no limit | explicit, audited retention |
| `ImapAllowAnonymous` / `Pop3AllowAnonymous` | any login is let in | `false` | developer mode, read-only |
| `Pop3DeleteEnabled` | DELE always | `false` | when turned on, it needs a permission |
| HTML sanitization | in the browser, can be turned off by anyone | on the server, can be turned off only by an Administrator | iframe with `sandbox` + CSP |
| `AuditRetentionDays` | n/a | 365 | 0 = no limit, or 30-3650 |

Unchanged from upstream (deliberately, this is a mail-capturing server): SMTP accepts mail without
authentication (`AuthenticationRequired=false`), the SMTP/IMAP/POP3 listeners listen on all interfaces
(`AllowRemoteConnections=true`), and the default SMTP has no TLS. Since ADR-099 the default IMAP and POP3 are encrypted (STARTTLS). Network protection comes from the firewall (the installer
creates rules only for `LocalSubnet` or the given addresses) and from listeners with TLS.

## Main options

| Option (`ServerOptions`) | CLI | Meaning |
|---|---|---|
| `Urls` | `--urls=` | web panel addresses |
| `Port`, `BindAddress`, `AllowRemoteConnections`, `DisableIPv6`, `TlsMode` | `--smtpport=`, `--bindaddress=`, `--allowremoteconnections`, `--disableipv6`, `--tlsmode=` | default SMTP listener |
| `ImapPort`, `ImapTlsMode` | `--imapport=`, `--imaptlsmode=` | default IMAP listener (empty port = off); `ImapTlsMode`: `StartTls` (default), `None`, `ImplicitTls` (IMAPS) |
| `Pop3Port`, `Pop3TlsMode`, `Pop3SecureConnectionRequired` | `--pop3port=`, `--pop3tlsmode=`, `--pop3secureconnectionrequired` | default POP3 listener, `Pop3TlsMode`: `StartTls` (default), `None`, `ImplicitTls`; without TLS, `SecureConnectionRequired` rejects USER/PASS |
| `TlsCertificate`, `TlsCertificatePrivateKey`, `TlsCertificateStoreThumbprint` | `--tlscertificate=` ... | certificate shared by all listeners with TLS |
| `TlsManagedCertificate` | none (set only by the panel) | certificate uploaded in the administrator panel; takes precedence over the ones above, see [TLS certificate in the panel](tls-certificate.md) |
| `ImapAllowAnonymous`, `Pop3AllowAnonymous`, `Pop3DeleteEnabled` | `--imapallowanonymous`, `--pop3allowanonymous`, `--pop3deleteenabled` | configuration/CLI only, deliberately not in the panel |
| `MaxMessageSize` | `--maxmessagesize=` | bytes, enforced by SIZE and DATA |
| `MaxConnections` | `--maxconnections=` | concurrent connections per listener |
| `MaxRecipientsPerMessage` | `--maxrecipients=` | RCPT TO per message |
| `ApiRateLimitPerMinute` | `--apiratelimit=` | API requests per minute and account |
| `ApiAnonymousRateLimitPerMinute` | `--apianonratelimit=` | API requests per minute and address, no identity |
| `HstsMaxAgeSeconds` | `--hstsmaxage=` | seconds |
| `NumberOfMessagesToKeep`, `MessageRetentionDays`, `MessageRetentionMaxStorageMb`, `MessageRetentionOverflowAction`, `AuditRetentionDays`, `RetentionCheckIntervalMinutes` | `--messagestokeep=`, `--messageretentiondays=`, `--auditretentiondays=` | see [Audit and retention](audit.md) |
| `FileLogEnabled`, `FileLogFormat`, `FileLogDirectory`, `FileLogRetentionDays`, `FileLogMaxFileSizeMb`, `FileLogMaxTotalSizeMb` | `--filelog`, `--filelogformat=`, `--filelogdirectory=`, `--filelogretentiondays=`, `--filelogmaxfilesize=`, `--filelogmaxtotalsize=` | see [Log files](log-files.md) |
| `DisableMessageSanitisation` | `--disablemessagesanitisation` | works only for the Administrator |
| `RequireApiTokenForExternalClients` | none (`ServerOptions__RequireApiTokenForExternalClients`) | default `true`: outside the web panel the API accepts only API tokens; set `false` only for migrating old scripts that use a session cookie (ADR-083) |
| `CreateInitialAdministrator` | none (`ServerOptions__CreateInitialAdministrator`) | default `false`, `true` in the Docker images: when there is no administrator at the start, the account `admin` is created with a one-time password in `initial-admin-password.txt` (ADR-097) |
| `LockSettings` | `--locksettings` | the Settings panel is read-only |
| `Users` | `--user=login=password` | **deprecated**, SMTP AUTH only for logins outside the database (passwords in the file in plain text, warning in diagnostics). SMTP AUTH, IMAP, POP3 and Web use accounts from the database (O3, ADR-040). Not editable in the panel since ADR-079: Access > Users offers "Import legacy SMTP users"; the per-account `DefaultMailbox` now lives on the account |

| Option (`ClientOptions`) | CLI | Meaning |
|---|---|---|
| `PageSize`, `AutoViewNewMessages`, `DarkMode` | none | panel defaults for new browsers |
| `InvertPreviewInDarkMode` | none | `true` (default): in dark mode the message preview has inverted colours; `false` = true colours ([details](api-send-import-bulk.md)) |

| Option (`RelayOptions`) | CLI | Meaning |
|---|---|---|
| `Enabled` | `--relayenabled` | consent to any sending to the outside |
| `SmtpServer`, `SmtpPort`, `TlsMode`, `Login`, `Password`, `SenderAddress` | `--relaysmtpserver=` ... | **legacy** (ADR-090): copied once into rules that have no server, then ignored. Set the server in each relay rule |
| `AutomaticEmails`, `AutomaticRelayExpression` | `--relayautomaticallyemails=` | **ignored** (ADR-048): what leaves is decided by the relay rules in the panel ([relay.md](relay.md)) |

## Special program commands

| Command | Action |
|---|---|
| `--bootstrap-admin --admin-user <login>` | creates the first administrator (password from stdin) and exits |
| `--deployment-info` | JSON with listeners, panel URLs, bootstrap state and relay (no secrets), used by the Windows scripts |
| `--service` | run as a Windows service |
| `--baseappdatapath=<directory>` | data directory |

Full list: `Huherko.FakeSmtp --help`.

## Mailbox routing and the ACL

The upstream mailboxes (`Mailboxes`, routing by recipient, headers, source) still decide **where** a copy of a
message goes. **Who** sees it is decided by the user's ACL rules (see [Roles and ACL](roles-and-acl.md)), independently of the
mailbox. The Administrator sees all mailboxes.

## Round 5 settings

- `ImapSecureConnectionRequired` and `Pop3SecureConnectionRequired` (default **true**): IMAP LOGIN/AUTHENTICATE and POP3 USER/PASS are refused until the connection is encrypted (STARTTLS/STLS or implicit TLS). Applies to listeners with a TLS mode; listeners with TLS mode `None` cannot upgrade and are not affected. The administrator can accept the risk and switch each off in Settings (IMAP / POP3 tab) or with `ServerOptions__ImapSecureConnectionRequired=false`.
- `MaxConnectionsPerClient` (`--maxconnectionsperclient=`, default 25, 0 = off): concurrent SMTP connections from one client address; the extra one gets `421 Too many connections`.
- The SMTP in-flight message memory budget is automatic (1/8 of the memory available to the process, 64-512 MB); over budget the sender gets `452`.
- Live-update (SignalR) connections are re-validated every 20 s and only same-origin connections are accepted on `/hubs`.
