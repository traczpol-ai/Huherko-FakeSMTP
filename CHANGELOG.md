# Changelog

All notable changes to Huherko FakeSMTP (the `fork-v*` releases) are listed here, newest first.
Sections: **Breaking changes**, **Added**, **Changed**, **Fixed**, **Upgrade notes**.
This file is maintained with every release (see [docs/releasing.md](docs/releasing.md)).

Requirements (unchanged since 1.0.8): Windows 10 1809 / Server 2019+, x64, PowerShell 7.4+. Since 1.0.5 the package and MSI are self-contained.

## [Unreleased]

## [1.2.1] - 2026-12-28

Three fixes. No breaking changes and no database migration.

### Fixed
- Installer: the picture on the first and the last page of the MSI wizard still had a Polish caption; it now says "based on smtp4dev". The comments and the built-in help (`Get-Help`) of the deployment scripts and the comments in `appsettings.json`, which the installer copies to the disk, are in English too.
- Message list and SMTP sessions: when the list was empty at first, the first click on "next page" stayed on page 1. The page number under the list now always shows the page that is displayed, also after a search.
- Possible loss of the latest data when the data directory disappeared for a moment while the program was running, for example a disconnected disk or network share. The program could create an empty database in its place, and SQLite then deleted the write-ahead log of the real one. A running program now only opens the existing database.

## [1.2.0] - 2026-12-26

### Breaking changes
- **IMAP and POP3 are encrypted by default (STARTTLS)**: `ImapTlsMode` and `Pop3TlsMode` are now `StartTls` instead of `None`, on the same ports. A password is accepted only over an encrypted connection. This also applies after an update, unless the settings contain an explicit `None`. Mail programs that use "no encryption" must be set to STARTTLS. Without your own certificate the server uses its self-signed one, which mail programs may warn about; install a certificate in Settings, TLS certificate. An administrator can turn the encryption off per protocol: the panel asks to accept the risk, the change is in the audit log, and the server log and Diagnostics keep warning.
- Docker: the first start creates the account `admin`, so the page `/setup` is closed in a new container. To use `/setup` with the one-time token as before, set `ServerOptions__CreateInitialAdministrator=false`.

### Added
- **Integrate with Entra ID**: the panel shows the application that will be created, the administrator presses **Connect**, signs in at Microsoft with a code, and the application exists in the own tenant with the right redirect URI and permissions, without a client secret. The settings are filled in, and nothing has to be registered before. Where the sign-in with a code is blocked, the window offers a command for Azure Cloud Shell.
- New IMAP and POP3 listeners start with STARTTLS, also in the API when `tlsMode` is missing; the mode None asks the administrator to accept the risk.
- Every installation ends with an administrator account. The page in the MSI wizard can no longer be skipped. A silent installation without `ADMIN_PASSWORD`, `install-service.ps1` in a session without a console and the first start of a container create the account `admin` with a random one-time password in the file `initial-admin-password.txt` in the data directory. Only the service account and administrators can read the file, the password has to be changed at the first sign-in, and the file is deleted then. Existing accounts are never changed.
- `--bootstrap-admin --generate-password` and `install-service.ps1 -GenerateAdminPassword` do the same on demand. `-SkipBootstrap` is obsolete and works like `-GenerateAdminPassword`.
- Linux, macOS and Docker: the keys of the session cookies are encrypted on the disk. The program creates the certificate for it at the first start, outside the data directory and readable only for its own account; an own PFX file can be set with `SessionKeys:CertificatePath` and `SessionKeys:CertificatePassword`. The warning "No XML encryptor configured" is gone. On Windows nothing changes, the system already encrypts these keys. Everybody signs in once again after the update. In Docker, mount a second volume at `/fakesmtp-keys` (see `docker-compose.yml`); with both volumes, sessions now survive a new container.

### Changed
- Indirect libraries that their parent packages still kept at older versions are raised too: NSec.Cryptography 26.4.0 with libsodium 1.0.22 (passkeys), Microsoft.Bcl.Memory 11.0.1, FSharp.Core 11.0.102 and TextMateSharp 3.0.2 (terminal interface); in the desktop app also Microsoft.Extensions.Http, Microsoft.Win32.SystemEvents, System.Drawing.Common and System.Formats.Cbor 11.0.1. The panel is built with vite 8.4.6. An obsolete reference to a code generation tool from 2017 is removed.

### Fixed
- Documentation of Entra ID: a redirect URI of the type **Web** always needs a client secret. Without a secret, use the type **Mobile and desktop applications**.
- Settings opened with an error and without the form until the page was reloaded when one request for the state of the server had failed, for example during a short network problem.
- A broken TLS certificate no longer stops an SMTP listener that does not use TLS.
- The warning about clear-text passwords also covers additional STARTTLS listeners when Require Secure Connection is off.
- Installer: `TLS_MODE=None` (`-TlsMode None`) turns TLS off for SMTP only, not for IMAP and POP3 as well.
- Linux: the key file of the self-signed certificate can be read only by the account of the program.
- The page **API (Swagger)** was empty, because the browser blocked its start script. It works again.
- The session view and the server log left a listener behind each time they were opened, so an open panel did more and more repeated work. They remove it now.
- The types of the panel code are checked in CI; the check had never worked because of its configuration, and the errors it found are fixed.
- Message counters are much faster in a large mailbox (PERF-002). Every folder of every mailbox was counted with its own two queries, and each of them walked all messages. The messages in scope are now read once, from an index that holds everything the counters need. At 100,000 messages one refresh takes about 0.07 s instead of 1.2 s for an administrator and 0.11 s instead of 2.5 s for a user with an access rule; when the account has also read, moved and removed most of the messages, about 0.35 s instead of 4 to 5 s. The numbers shown are the same.
- IMAP: a message with a malformed header is described like any other. A missing or broken `Content-Type` counts as plain text, and an address header that cannot be read is empty, where the server used to refuse `BODYSTRUCTURE` or `ENVELOPE` of that message (S8-006).

### Security
- Entra ID: a pending link (UPN only) is completed only by the claims `preferred_username` or `upn`, no longer by `email`, because a guest account can carry any mail address. Existing links are not affected.
- Entra ID: a new tenant saved without a redirect URI gets the address the administrator is using (`https` or `localhost`), so sign-in does not depend on the address in each request. Existing tenants are not changed; the page Entra ID now shows a message with the tenants that need a redirect URI.
- The Content-Security-Policy of the panel no longer allows inline styles or files from other servers. A message is shown in a page with its own policy; when an administrator shows the original message, its remote images still appear. See [docs/panel-csp.md](docs/panel-csp.md).
- Policy violations are reported with `report-to` instead of the deprecated `report-uri`, and they still arrive over plain HTTP. The report format of Safari is understood as well.

### Upgrade notes
- Mail programs that read over IMAP or POP3 without encryption must be set to STARTTLS (see Breaking changes). This applies on every system.
- Linux, macOS and Docker: everybody signs in once again, and Docker needs the second volume `/fakesmtp-keys` to keep sessions over a new container (see above). On Windows the sessions stay.
- One database migration, `AddMessageCountersIndex`, replaces an index automatically at the first start; on a very large database this can take a few seconds.

## [1.1.0] - 2026-12-24

A new wiki in the panel and on GitHub, the last Polish texts of the panel and the installer in English, and all external components at their latest stable versions. No breaking changes and no database migration.

### Added
- New wiki in the panel: 100 articles about every function, with steps, options and defaults, examples, known problems and limits. Search that ignores accents and case and forgives small typing errors, table of contents, previous and next article, both themes, narrow screens, and it works without an Internet connection. More "?" links lead from the screens to the right article; links to the old wiki pages still work. The same articles are published in the Wiki tab on GitHub.

### Changed
- External components updated to the latest stable versions: NuGet Acornima 1.9.6, Html2Markdown 9.0.0.26 (a new major version, used only by the terminal interface), HtmlAgilityPack 1.13.2, System.Linq.Dynamic.Core 1.8.2; npm (panel) axios 1.23.0 and small transitive updates; build and test tools dotnet-ef 11.0.1, Semgrep 1.190.0, OSV-Scanner 2.8.1, OWASP ZAP 2.17.1, k6 2.4.0, Playwright 1.66.1. .NET 11.0.1, WiX 7.0.1, the GitHub Actions and all other packages were already current. TypeScript stays at 6.0.3, because typescript-eslint does not support TypeScript 7 yet.
- The descriptions of the API operations in the API browser and in the API document are in English.
- When the database file is damaged, the program stops at the start with one message that names the file and says what to do, instead of an error report with a stack trace.
- Less noise in the server log: normal steps of a database update and broken form requests from outside are no longer logged as warnings or errors.
- The old library `srcdoc-polyfill` is removed from the panel, and `lodash.isequal`, which is no longer maintained, is replaced by `fast-deep-equal`.

### Fixed
- The API browser no longer keeps requests that can contain a password or a token (relay rules, certificates, server settings and others) in its history; entries stored by an older version are removed.
- Desktop app: the option "Minimise to system notification tray icon" had no effect and was not saved. It works now and is off by default.
- The default theme that the administrator set is used right after the first sign-in, not only after the page is loaded again. The sign-in page no longer causes a refused request (401).
- The old wiki described the removal of data by the uninstaller, passkeys, the relay server and several default values wrongly.
- The installer no longer mixes Polish into its windows: the titles of the removal and update windows, one line of the installation log and the progress texts of Windows Installer itself ("Stopping services"), which Windows showed in the language of the system.
- The last Polish texts of the web panel are in English: the About window and its link on the sign-in page, the messages after saving a user or a listener, and the note under the access rule preview.

### Security
- Every response has the header `Cross-Origin-Resource-Policy: same-origin`, and over HTTPS and on localhost also `Cross-Origin-Opener-Policy: same-origin`, so other websites cannot embed files of the panel or keep a link to its window.
- Line breaks in values that come from a client cannot add false lines to the server log any more (deleting all messages, blocked relay).

### Upgrade notes
- Update directly from an earlier version; no settings have to be changed.
- From 1.0.26 or older, read the breaking changes and upgrade notes of 1.0.27 first (stricter SMTP, `Bcc` by permission, one database migration).

## [1.0.29] - 2026-12-23

All logs can also be written to files for Wazuh and other log collectors. No breaking changes and no database migration. This release replaces 1.0.28, which was published without its files.

### Added
- Log files: the server log, audit log, read log, finished SMTP sessions and CSP violations can also be written to files, so that Wazuh or another log collector can forward them. Off by default; an administrator turns it on in **Settings > Log files**. Formats: JSON (Wazuh, Splunk, Loki, Sentinel), ECS (Elastic, OpenSearch), GELF (Graylog), CEF (ArcSight) and LEEF (QRadar). Files are archived by day and size and deleted by age and disk space. Rules and agent settings for Wazuh 4.x are in `deploy/wazuh`. See [docs/log-files.md](docs/log-files.md).
- Diagnostics shows the state of the log files and warns when events could not be written.

### Upgrade notes
- Nothing changes after the update until an administrator turns the log files on.

## [1.0.27] - 2026-12-23

Stricter SMTP, the `Bcc` header only for users with the permission, and an installer in English. **This release has breaking changes**: read the first section and the upgrade notes before the update. One database migration.

### Breaking changes
- SMTP: `MAIL` is refused with `503` until the client sent `EHLO` or `HELO`. After `STARTTLS` the client has to greet again. Mail programs and libraries always do this; a hand-written script may need one more line.
- SMTP: a badly written address in `MAIL` or `RCPT` is refused with `501`, for example without angle brackets, without a closing bracket, with a space inside or without a domain (`<root>`; only `RCPT TO:<postmaster>` may leave it out). `<user@localhost>`, plus addresses, quoted names and an empty sender (`<>`) work as before.
- A user without the permission "Can see all recipients (incl. BCC)" no longer sees the `Bcc` header of a message: not in the message view, the source, the download or an export, and not over IMAP or POP3. The administrator gives the permission to a user or a user group; it is off by default, and administrators always see everything. The stored message is not changed.

### Changed
- The Windows installer (wizard, error messages, log) and the installation scripts are in English. Error numbers (`FAKESMTP-250xx`), MSI properties and exit codes are the same; the scripts now start an error line with `ERROR (<code>)`.
- The descriptions of the two roles are in English.

### Fixed
- Panel: in windows of about 1300-1400 px the page moved up by one line when "Connecting..." disappeared from the header, so a click made at that moment could be lost. The header now stays on one line and shortens the version text instead.
- A relay error no longer tells a user without the permission the address of a hidden recipient.
- Windows installer: an update always writes every program file. Windows Installer skips a file whose installed copy has a higher file version and then deletes that copy together with the old version, so an update with an older library file could end without that file.

### Security
- The library `domutils` (part of the HTML compatibility check in the browser) is updated from 3.2.2 to 4.1.2 because of GHSA-42h4-gpjh-8xhf and four related advisories. The panel does not call the affected functions.

### Upgrade notes
- One database migration. At the first start the server reads the stored messages once to find `Bcc` headers.
- Mail clients of users without the permission download their folders again once. A message with a `Bcc` header that a client saved earlier stays in that client.
- An update replaces the earlier version although its installer was in Polish.

## [1.0.26] - 2026-12-22

Security and maintenance release: the result of the stage 11 audit (see [docs/security/audit-stage11.md](docs/security/audit-stage11.md)). Upgrading from 1.0.25 is recommended. No database migrations.

### Security
- SMTP: only `<CRLF>.<CRLF>` ends the message data of a client that uses CRLF. `<LF>.<LF>`, and a stray carriage return next to the dot, used to end it too, so a message passed on by another mail server could carry hidden commands and store a second message with a forged sender (SMTP smuggling). A client that ends the `DATA` command itself with a bare line feed (a script, telnet) still works as before. (S11-018)
- HTML sanitiser: markup that browsers read differently from the server's parser (`<%`, `javascript&colon;`, character references without a semicolon, duplicated `http-equiv`, unterminated `url(`) no longer passes. The sandboxed preview and the Content-Security-Policy were further barriers. (S11-001 to S11-003)
- Export: a user's folder named `..` or `C:` can no longer place files outside the folder where the exported archive is unpacked. (S11-004)
- SMTP and POP3: a client that connects and stays silent in the TLS handshake is disconnected after 30 seconds instead of holding its connection slot. (S11-005)
- Relay rules: the stored password is not kept when the target server of a rule changes; it has to be typed again. It could otherwise be sent to another server. (S11-011)
- Reply: the sender of the original message is quoted as text. Its address in angle brackets used to disappear, and markup in a crafted From header (for example a remote image) was put into the reply. (S11-016)
- Windows installer: a drive root or a system directory is refused as the data directory (`DATADIR`, `-DataDir`) and as the program directory (`INSTALLDIR`, `-InstallDir`), and the uninstaller never deletes one. (S11-021)
- SMTP: `STARTTLS` ends a message that was started before TLS, and a second `STARTTLS` is refused. (S11-027)
- `--debugsettings` hides passwords. (S11-032)

### Changed
- `POST /api/Server`: a setting that is left out of the request stays as it is. It used to be reset to 0 or false, and a request without `isRunning` stopped the listeners. Requests that send all settings work as before. (S11-024)
- The sender address of a relay rule is also used by Compose, Send and Reply. (S11-026)
- A relay rule that points to a listener of this server is refused when it is saved. (S11-031)
- The remaining Polish server messages are in English (search errors, user administration, first setup, command line). (S11-033)
- Export: at most 20 unfinished export jobs per user. (S11-010)
- A mail folder name made only of dots is refused. (S11-004)
- An SMTP session that is still open cannot be deleted (409); deleting all sessions leaves the open ones. (S11-013)
- At most 8 messages are relayed at the same time. (S11-012)

### Fixed
- Panel: the search box and the field filters work at once. They took effect only when something else refreshed the message list, for example new mail. The panel now also shows when live updates have stopped, and the button to reconnect works. The page size is limited to 1000; a larger one left the list with an error. (S11-019)
- SMTP and POP3 listeners keep accepting connections after a failed accept; the SMTP one stopped for good while it was still shown as running. (S11-006)
- SMTP: client text with braces in a reply (for example `{0}`) no longer drops the session. (S11-007)
- POP3: an empty line is answered with an error instead of dropping the session; messages are sent in blocks instead of byte by byte. (S11-008)
- The message queue can no longer be blocked by the code that waits for its result. (S11-009)
- An export job that fails unexpectedly ends as failed instead of staying "running". (S11-010)
- Relay: attachments reach every target server and not only the first one, bounces keep their empty sender, one invalid recipient no longer stops the others, connections are closed, and Compose and Reply also refuse this server's own listener as the target. (S11-012)
- 400 with a reason instead of 500 for server settings with missing or unknown values, an attachment over the size limit in Compose, and an invalid relay address. (S11-014)
- "Mark all as read", "delete all" and the start of the server no longer load whole messages into memory; the MIME data of messages without text is not computed again at every start. (S11-015)
- Excel export no longer fails when a long text or folder name is cut in the middle of an emoji. (S11-020)
- Saving settings in the terminal interface keeps the other sections of the settings file and does not replace a damaged file. (S11-022)
- Saving settings in the terminal interface no longer switches IMAP and POP3 on when they are off; an empty port means off. "Delete All" there empties every mailbox and not only the first one. (S11-023)
- The syntax check in the JavaScript expression editor works again; the enforced Content-Security-Policy made it report every expression as invalid. (S11-017)
- The settings file is replaced in one step and has one lock for all its writers, so a crash or two changes at the same time cannot damage it. (S11-025)
- SMTP: a message that cannot be stored is answered with 451 instead of a closed connection. (S11-034)
- Cancelling an export at the moment it ends, an IMAP command on a locked database, and the number of messages in the audit entry of "delete all". (S11-028 to S11-030)

### Upgrade notes
- Relay rules: when the target server of a rule changes, its password has to be typed again. A rule that already points to a listener of this server must be corrected before the rules can be saved again.
- Relay rules with a sender address: Compose, Send and Reply now use that address too. Clear the field to keep the sender chosen in the dialog.
- Scripts that call `POST /api/Server` may send only the settings they change. A script that left a setting out on purpose to reset it has to send the value now.
- Installer: `DATADIR` and `INSTALLDIR` must be a folder of their own, not a drive root or a system directory.

## [1.0.25] - 2026-12-22

Security maintenance release: upgrading from 1.0.24 is recommended. No database migrations, no breaking changes.

### Security
- YamlDotNet is pinned to 18.1.2. Version 16.3.0, pulled in indirectly by NSwag, became subject to the high-severity advisory GHSA-r5w3-c3gf-w53h on 2026-12-22, and the package scan blocked the 1.0.24 pipeline. The server code does not parse YAML, so 1.0.24 was not known to be exploitable, but the vulnerable library was part of its package.

### Changed
- External components updated to the latest stable versions: NuGet MailKit and MimeKit 5.2.0, Markdig 1.8.0, AngleSharp 1.11.3, Acornima 1.9.5, Html2Markdown 8.1.6.25, MsgReader 6.2.2, Serilog.Sinks.EventLog 5.0.0, Microsoft.Playwright 1.66.1; npm (panel) vue 3.5.48, vue-router 5.7.6, vite 8.4.5, element-plus 2.14.10, @vitejs/plugin-vue 6.1.2, eslint-plugin-vue 10.14.0, html-validate 11.30.0, globals 17.15.1; GitHub Action marocchino/sticky-pull-request-comment 4.0.2. All other actions, base images and packages were already current. TypeScript 7 is not adopted yet (a new major version, not compatible with the panel's toolchain). `npm audit` reports no vulnerabilities in production dependencies.

## [1.0.24] - 2026-12-21

Upgrading from 1.0.23 is recommended: relaying no longer blocks the SMTP server, and the panel Content-Security-Policy is enforced. No database migrations.

### Breaking changes
- **The panel Content-Security-Policy is enforced by default.** `ContentSecurityPolicyMode` now defaults to `Enforce` (was `ReportOnly`): the browser blocks what the policy does not allow and still reports it to `/csp-report`, where each distinct violation is logged as `CSP violation: ...` (the line used to start with `CSP report-only violation`). Scripts, frames and connections are limited to the panel's own origin; images, styles and fonts may come from http(s) hosts so that the message preview still shows the original of a message when an administrator switches the HTML sanitiser off (the preview frame inherits the panel policy and adds its own). The panel itself needs nothing the policy forbids (scripts, styles, workers, images and the SignalR connection are all same-origin or `blob:`/`data:`), and a browser test now walks every panel screen, the Wiki, the API Browser, a message with an HTML body, the themes, Settings and the export wizard in Chromium, Firefox and WebKit and fails on any violation. If a customisation of the panel (for example a custom script or a remote image added to the branding) is blocked, set `ContentSecurityPolicyMode` to `ReportOnly` (blocks nothing, only reports) or `Off`. An empty or unknown value now enforces instead of reporting only. See [docs/panel-csp.md](docs/panel-csp.md).

### Changed
- CI now runs the panel form tests (xUnit with Chromium, 51 tests) and the browser tests of the relay rules screen, which previously ran nowhere, and covers the forms that were missing.

### Upgrade notes
- If a customisation of the panel is blocked by the now enforced policy, set `ContentSecurityPolicyMode` to `ReportOnly` to go back to the previous behaviour (nothing is blocked, violations are only logged as `CSP violation: ...`), or to `Off`.
- Relay is done in the background after the message is stored and acknowledged, so a message is accepted even if the relay target is slow or down; look at the message's relay error to see a failure.
- A relay rule whose target is this server's own SMTP listener can still be saved, but its messages are not relayed: the attempt is refused at relay time and the message shows the relay error "Relay target ... is this server's own SMTP listener". Choose another target server in the rule.

### Fixed
- A relay rule whose target server did not answer made the sending client time out, and after that the server accepted no more mail. The relay ran inside the single message-processing queue, before the SMTP reply, so a slow or hanging target blocked every later message. Messages are now stored and acknowledged first and relayed in the background; the result (error or relay records) is added to the message afterwards. The relay connection and read timeout is 20 seconds instead of two minutes, and each failure is logged and shown as the message's relay error.
- A relay rule whose target is this server's own SMTP listener (for example the rule's host and port equal the listener's) is rejected with a clear error ("Relay target ... is this server's own SMTP listener"). Before, the server connected to itself and waited for a banner it could not send, which hung it.

## [1.0.23] - 2026-12-21

Fixes a defect in 1.0.22: saving relay rules from the panel always failed. Upgrading from 1.0.22 is recommended; no migrations, no breaking changes.

### Fixed
- Saving relay rules from the panel always failed with "A rule must have at least one condition", whatever was typed in the expression box (for example `SENDER_EMAIL = user@example.com`): the panel did not send the expression to the server. It is sent now; tests cover quoted and bare values, with and without spaces around `=`.

## [1.0.22] - 2026-12-21

### Breaking changes
- **The relay SMTP server is set only in the relay rules (ADR-090).** The global "Configure relay SMTP server" section (server, port, TLS, login, password, sender address) is removed from Settings > Message Relay, from the Settings API (`relaySmtpServer`, `relaySmtpPort`, `relayTlsMode`, `relayLogin`, `relayPassword`, `relaySenderAddress` are gone from `GET/PUT /api/server`) and from the terminal settings dialog. Every Forward and Redirect rule now needs its own target server; saving a rule without one is refused (`400`, `rules[n].targetHost`). Each rule also has an optional login, password and sender address (new API fields `targetLogin`, `targetPassword` (write only), `hasTargetPassword`, `senderAddress`; `defaultServer` is gone from `GET /api/admin/relay-rules`). "Allow external relay and delivery" is now the only relay switch in Settings and is enough to allow sending.

### Added
- `tools/diagnostics/Export-FakeSmtpDiagnostics.ps1`: collects anonymised diagnostics of an instance for a time range (`-From`, `-To`) into one ZIP, to investigate restarts, crashes and memory drops such as the jump at about 1190 minutes of the 24 h soak. It gathers the Windows Event Log (service crashes and restarts, computer restarts, low memory), service and process start times, the API (version, settings, `/api/admin/diagnostics`, server log of the range), and soak samples with every large memory drop, and writes a `summary.md` with a timeline. Tokens, passwords, e-mail addresses, URLs, IP addresses, host, domain and user names and message subjects are replaced by consistent pseudonyms, and the ZIP is not written if a leak check finds a known name. `-WhatIf` shows the plan without reading or writing. See [docs/diagnostics-export.md](docs/diagnostics-export.md).

### Upgrade notes
- This is a breaking release for scripts that read or write the relay settings through `GET/PUT /api/server` or `GET /api/admin/relay-rules` (see Breaking changes). Review your relay rules after the upgrade.
- One more database migration (the PERF-001 indexes, see Fixed) runs automatically at the first start; on a very large mailbox creating the indexes can take a few seconds.
- At the first start of this version, every existing Forward or Redirect rule that has no server gets the former global server (host, port, TLS) and its login and password, and the former sender address is copied into the rules that have none, so nothing needs to be re-entered. Rules that already had their own server keep it (still unauthenticated unless you add a login) and get the former sender address. If every rule already had its own server when you upgrade, the former global sender address and credentials are not carried over. The old `RelayOptions:SmtpServer`, `SmtpPort`, `TlsMode`, `Login`, `Password`, `SenderAddress` settings may stay in the settings file; they have no effect afterwards. A rule password is stored in the database (as the global one was stored in the settings file), never returned by the API and never logged.

### Fixed
- Saving relay rules with an invalid rule now says why: the red banner lists every problem with the rule number, name and field (it used to show only "Invalid relay rules." with the reasons further down under the fields), and expression errors give the character position in English. `SENDER_EMAIL="address"` (a quoted literal) was always valid; tests added.
- Message list and counters no longer slow down as the mailbox grows (PERF-001, found by a 24 h soak where the API p95 rose from 20 ms to 2.8 s at about 85,000 messages). The list ordered by `(ReceivedDate, Id)` could not use the `(MailboxFolderId, ReceivedDate)` index and joined mailbox and folder by name, so every page scanned and sorted all messages with their body text. The mailbox and folder are now resolved to ids, the page is selected by id first, and a new migration replaces the index with `(MailboxFolderId, ReceivedDate, Id)` and adds `(MailboxId, ReceivedDate, Id)` and `(MailboxId, MailboxFolderId, IsUnread)`. At 100,000 messages the first page takes about 125 ms instead of 990 ms on the test machine, and the cost no longer depends on the page.
- `tools/qa/soak/Invoke-FakeSmtpSoak.ps1`: reconnects when the SMTP connection has been idle for more than 15 s or open for more than 10 min. The server closes idle SMTP connections after 30 s and any session after 15 min, and the single-threaded script could hit either; that was counted as a failed send (a 24 h run reported 594). The reconciliation now compares sequence numbers instead of counts (a send that failed on the client but was stored no longer hides a missing acknowledged message) and reports the missing numbers as ranges plus `storedUnacknowledged`.
- The HTML validation web worker no longer uses `eval`/`new Function`: html-validate compiled its JSON schemas with Ajv at run time, which an enforcing Content-Security-Policy would block without `'unsafe-eval'`. The client bundle now replaces Ajv with a shim that accepts the application-supplied configuration without compiling code; validation of the message body is unchanged. The CSP stays in Report-Only mode and `'unsafe-eval'` is not needed.

## [1.0.21] - 2026-12-19

### Fixed
- QA stage 7 (black-box suite [tools/qa](tools/qa), [docs/testing.md](docs/testing.md)): `GET /api/Messages/{id}/raw` no longer returns garbled text for 8-bit UTF-8 multipart messages (QA-001); SMTP no longer sends `250 Mail accepted` before the message is stored, so an acknowledged message is not lost on a crash and a storage failure no longer yields `250` (QA-002); the message list pages in SQL instead of loading the whole mailbox (a page of 50 from 25,000 messages took 450 ms, QA-003); the toolbar Delete button no longer fails with "t.map is not a function" (QA-004); the message list no longer keeps the old row order when the sort changes during a refresh (QA-005); `PUT /api/admin/branding/name` without `instanceName` answers `400` instead of silently resetting the name, an empty string still resets (QA-007); `index.html` no longer contains inline scripts that the panel's own Content-Security-Policy refuses (QA-009).
- QA stage 10: SMTP `DATA` without a valid recipient now answers `503 Bad sequence of commands` (RFC 5321 4.1.4) instead of accepting the message (QA-011); the EHLO keyword is `SIZE <n>` instead of `SIZE=<n>` (RFC 1870, QA-010); the `qa-*` reports no longer fail on master because a sibling workflow does not run on push (QA-013).
- Linux Docker image: added a `HEALTHCHECK` using the new anonymous `GET /api/health` (database and SMTP state, `503` when the database is unreachable) (QA-012).
- Security stage 8 (independent tests under load and failure, [tools/stage8](tools/stage8), workflow `security-stage8`): concurrent logins and logouts of one account no longer answer HTTP 500 (S8-001); IMAP FETCH of a message whose multipart Content-Type has no usable boundary, or any command that fails inside the server, now gets an answer instead of hanging the client (S8-002); IMAP BODYSTRUCTURE/ENVELOPE values taken from a received message are escaped and kept on one line, and error texts are no longer echoed to the client, so a message can no longer break the reader's FETCH response (S8-003); the `Server: Kestrel` header is removed (S8-004).

### Added
- `GET /api/health` (anonymous): reports the database and SMTP state, `503` when the database is unreachable; used by the Docker `HEALTHCHECK` (QA-012).
- `tools/qa/soak/Invoke-FakeSmtpSoak.ps1`: a PowerShell 7 soak test (send, read, sample, reconcile) for your own instance, 12-24 h; see [docs/soak-test.md](docs/soak-test.md). Stage 10 also adds the quality gate, contract, property, conformance, idempotency, configuration, chaos and Docker tests ([docs/testing.md](docs/testing.md)).
- **API rate limit (S8-005)**: `/api/*` answers HTTP `429` with `Retry-After` when a signed-in account (cookie or API token) sends more than `ApiRateLimitPerMinute` requests in a sliding minute (default 1200) or a caller without an identity (sign-in, set-up) more than `ApiAnonymousRateLimitPerMinute` from one address (default 600). `0` turns a limit off. Set in `appsettings.json`, the environment (`SERVEROPTIONS__APIRATELIMITPERMINUTE`) or with `--apiratelimit=` / `--apianonratelimit=`; changes apply without restart. Static files and the live-updates hub are not counted. Scripts that poll faster than 20 requests per second per account need a higher value.
- Security stage 8: workflow `security-stage8` (authorization under concurrency, session stress, SHA-256 integrity, failure injection, hostile MIME corpus and seeded fuzz with IMAP/POP3 read paths, hostile-message UI tests; a long fuzz job for the isolated runner) and the report `docs/security/security-stage8.{md,html,json}` with `security-stage8-coverage.csv`.
- Audit stage 6: workflow `audit-stage6` (inventory, SMTP / API / UI / database / performance tests, restart and damaged-database tests, regression table) and the report `docs/security/audit-stage6.{md,html,json}`. No application code changed.

### Changed
- Database index `(MailboxFolderId, ReceivedDate)` on `Messages` so listing a folder no longer scans and sorts it (QA-006).

### Upgrade notes
- One database migration, `AddMessageFolderReceivedDateIndex`, runs automatically at the first start; on a very large database creating the index can take a few seconds. No settings change is needed.
- Scripts that poll the API faster than 20 requests per second per account now meet the new rate limit (HTTP `429`); raise `ApiRateLimitPerMinute` if needed.

## [1.0.20] - 2026-12-17

### Breaking changes
- **Clear-text IMAP/POP3 sign-in is refused by default (owner decision after security audit round 5)**: `ImapSecureConnectionRequired` and `Pop3SecureConnectionRequired` now default to `true`. On a listener that has a TLS mode (`StartTls` or `ImplicitTls`) the password (LOGIN, AUTHENTICATE, USER/PASS) is accepted only after STARTTLS/STLS or on implicit TLS. Listeners with TLS mode `None` are not affected (there is nothing to upgrade to; the diagnostics keep warning about them). An administrator can accept the risk and switch the setting off per protocol in Settings (IMAP and POP3 tabs, Require Secure Connection), in `appsettings.json` or with `ServerOptions__ImapSecureConnectionRequired=false` / `ServerOptions__Pop3SecureConnectionRequired=false`; the change is audited and the diagnostics then report the clear-text listener. Clients that used plain `LOGIN` on a STARTTLS listener must enable STARTTLS.
- **Linux Docker image, container runs without root** (never released officially, so nothing to migrate): the container now runs as the unprivileged `app` user, so it listens on ports above 1024: web **8080**, SMTP **2525**, IMAP **1143**, POP3 **1110** (was 80, 25, 143, 110). `docker-compose.yml` maps them to the usual host ports. The data directory is now inside the declared volume (`/fakesmtp/HuherkoFakeSMTP`); before, `XDG_CONFIG_HOME=/` put the data in `/HuherkoFakeSMTP`, outside the volume. A new `container` job in the security workflow builds the image and checks the user, the ports and the writable data directory.
- **External API access requires API tokens (since 1.0.13, restated)**: `ServerOptions:RequireApiTokenForExternalClients` is `true` by default; scripts that call the API with a login cookie get `401`. Create an API token in the panel.

### Added
- **Share imported messages (ADR-089)**: the person who imported an `.eml`/`.msg` file decides who can see it, also after the import. New **Share...** button in the message view and `GET/POST /api/messages/{id}/shares`, `DELETE /api/messages/{id}/shares/{grantId}` (owner and administrators only; everyone else gets `404`). Grants for users and user groups can be added and revoked at any time; revoking takes effect at once in the web interface, API, IMAP, POP3 and exports. The owner's own access cannot be revoked, recipients of a share cannot share further, and SMTP mail (ACL rules) is not shareable. Audited as `message.shared` and `message.share_revoked`. Import now removes `Bcc` and `Resent-Bcc` headers from the stored message so shared copies, IMAP, POP3 and exports cannot reveal hidden recipients (the addresses stay in the envelope, visible to administrators only).
- **Security audit round 3 tooling** (`.github/workflows/security-audit-round-3.yml`): runs `security.yml` and adds an SMTP/MIME mutational fuzzer (`tools/security/fuzz_smtp.py`, crash files and `--replay`), Schemathesis against the OpenAPI document and CycloneDX SBOMs (NuGet and npm). `pentest.py` gained 20 round 3 checks.
- **OAuth2 (XOAUTH2) for mail clients**: IMAP (`AUTHENTICATE XOAUTH2`), POP3 (`AUTH XOAUTH2`) and SMTP accept an account's API token as the access token. Accounts that require a passkey can no longer sign in to IMAP, POP3 or SMTP with a password (security re-audit RA-008); use OAuth2 with an API token. The same applies when password sign-in is turned off (SSO only). Administrators are exempt.
- **Automated security testing** (`.github/workflows/security.yml`, [docs/security-testing.md](docs/security-testing.md)): CodeQL and Semgrep (SAST), OSV-Scanner, `npm audit` and `dotnet list package --vulnerable` (dependencies), Gitleaks (secrets), Trivy (Dockerfiles), OWASP ZAP baseline and 100+ API/SMTP penetration checks (`tools/security/pentest.py`) against a local throw-away instance. Runs on every pull request, every push to `master`, daily at 03:17 UTC and on demand; produces `security-report.html`, `.json` and `.md` as an artifact. An open Critical/High finding or a scanner that did not run fails the run.
- **Server Log**, **Sessions**, **Audit** and **Read log**: a **days** box (default 1 = last 24 hours, remembered per browser) and a date-time range picker (From-To, overrides days). The number of rows shown stays selectable with the page size. `GET /api/ServerLog/entries` and `GET /api/Sessions` accept `days`, `from` and `to`.

### Fixed

- Security audit round 5 ([docs/security/security-audit-stage5.md](docs/security/security-audit-stage5.md)): an open live-updates (SignalR) connection is now closed within about 20 seconds after logout, session revocation, demotion, account disabling, password change or API-token revocation (R5-001); the hub only accepts same-origin connections (`Sec-Fetch-Site`/`Origin`, R5-002); the SMTP in-flight buffer budget now scales with the memory available to the process and is held until the message is stored, so 100 parallel large messages no longer get the process OOM-killed (R5-007); a single client address can hold at most `MaxConnectionsPerClient` (default 25) SMTP connections (R5-009); the unused `/usr/bin/pebble` binary with fixable HIGH CVEs is removed from the Linux image (R5-008). New setting `ImapSecureConnectionRequired` refuses IMAP LOGIN/AUTHENTICATE before STARTTLS (R5-006); see Breaking changes for the default. New CI: `security-audit-round-5.yml` (IMAP/POP3 TLS checks, image CVE scan, SMTP memory load in a limited container).
- Security audit round 4 ([docs/security/HUHERKO-FAKESMTP-SECURITY-AUDIT-04.md](docs/security/HUHERKO-FAKESMTP-SECURITY-AUDIT-04.md)): a user an imported message was shared with can no longer delete the owner's copy for everyone (single, bulk and delete-all, also over IMAP/POP3); recipients remove it from their own view with the trash (R4-001); a multipart field name with unbalanced brackets no longer gives HTTP 500 on import but 400 (R4-002, found by Schemathesis). Workflows: every GitHub Action is pinned to a commit SHA, the unsafe `/rebase` comment workflow is removed, contexts no longer expand into scripts. `pentest.py` gained 12 round 4 checks.
- Security audit round 3: a finished export can no longer be downloaded after the owner lost the matching `EXPORT_*` permission (or `EXPORT_OTHER_USERS` for another mailbox) or was disabled (R3-001). A message whose MIME parts are nested deeper than 12 levels no longer breaks the message view with HTTP 500; deeper parts are not listed and a warning is shown (R3-002). Details: [docs/security/HUHERKO-FAKESMTP-SECURITY-AUDIT-ROUND-3.md](docs/security/HUHERKO-FAKESMTP-SECURITY-AUDIT-ROUND-3.md).
- EML/MSG export: entry names built from a subject no longer contain `:`, quotes or wildcards on any host (SA-012).
- POP3 hardening (security audit): a command line is limited to 8192 bytes (`-ERR Line too long`, the session ends; before, the server buffered a line of any length), an idle session ends after 10 minutes, and `MaxConnections` now also applies to POP3 (`-ERR Too many connections`) and IMAP (`* NO ... too many connections`).
- SMTP limits (security audit): new settings `MaxConnections` (concurrent connections per listener, default 100; extra clients get `421 Too many connections`) and `MaxRecipientsPerMessage` (default 100; the extra recipient gets `452 Too many recipients`). `0` switches a limit off. Set them in `appsettings.json`, the environment (`SERVEROPTIONS__MAXCONNECTIONS`) or with `--maxconnections=` / `--maxrecipients=`; there is no field for them in the web settings yet.
- HTTPS panel: `Strict-Transport-Security: max-age=15552000` (180 days) is sent on HTTPS requests only, without includeSubDomains or preload. `HstsMaxAgeSeconds` (`--hstsmaxage=`) changes it, `0` turns it off. Browsers remember HSTS per host name, so a host that later needs plain HTTP must wait for the max-age to run out (or the user clears the entry).
- Security audit (2026-12): outside the Development environment an unhandled error no longer returns the ASP.NET developer exception page (stack trace, source paths, request headers and cookies); it returns a generic 500. A missing file no longer reveals its server path.
- The panel sends `X-Frame-Options: SAMEORIGIN` (no clickjacking from other origins; the message preview still works), `Referrer-Policy: no-referrer` and a restrictive `Permissions-Policy`.
- SMTP: `MAIL FROM ... SIZE=n` with `n` above the configured limit is now refused with `552` right away (the asynchronous parameter check was never awaited, so it was ignored; the limit was still enforced during DATA).
- Panel Content-Security-Policy in **report-only mode** (`ContentSecurityPolicyMode`, default `ReportOnly`): the browser blocks nothing and reports what the policy would block to `/csp-report`; each distinct violation is written to the server log as `CSP report-only violation ...` (no query strings, at most 200 distinct). `Enforce` blocks, `Off` sends no header. Switch to `Enforce` only after the log stays quiet during normal use; the known first report is the inline colour-scheme script in `index.html`. See [docs/panel-csp.md](docs/panel-csp.md).
- Web client: `css-what` is overridden to 8.1.0 (the 6.x line that `@jsx-email/doiuse-email` pulls in has three advisories and no fix) and the e-mail compatibility check skips HTML whose CSS nests deeper than 64 brackets, so a crafted message cannot exhaust the parser's stack. `npm audit` reports 0 vulnerabilities.
- Attachment download names given by the sender are reduced to a plain file name (no `../`, drive letters, control or reserved characters) before they reach `Content-Disposition`.
- `Dockerfile.linux` and `Dockerfile.linux.arm64`: one `apt-get update && install --no-install-recommends` layer without the package lists.

### Changed
- Read log shows the message subject, the received date and time, the sender (From) and the recipients (To) in each entry, in the CSV export (new `To` column) and in a new Recipient filter. Recipients are stored from this version on; older entries keep subject, sender and received date but show an empty To.
- Audit no longer lists `message.admin_read` events (UI, API, CSV export); they belong to the Read log. Old rows stay in the database.
- The in-memory server log buffer holds up to 10,000 entries (was 500) and drops entries older than 31 days, so longer periods can be shown. The log is still kept only in memory and is lost on restart.

### Upgrade notes
- No database migration in this release.
- Check mail clients that use plain `LOGIN` on a STARTTLS listener before upgrading (see Breaking changes).

## [1.0.19] - 2026-12-16

### Added
- **Remember device** checkbox in the message preview: while ticked, the chosen preview device stays when other messages are opened (instead of resetting to Normal). Session-only: signing out unticks it and clears the remembered device.

### Changed
- README has a Downloads section with links to the releases and to CHANGELOG.md.

### Upgrade notes
- No database migration in this release.

## [1.0.18] - 2026-12-16

### Added
- Separate admin-only **Read log** (ADR-088): an audit record (`message.read`) of every message read by every account via the web panel, API and tokens, IMAP FETCH and POP3 RETR/TOP. Filters, CSV export and retention settings. The general audit log stays write-only.

### Changed
- Preview device list is sorted alphabetically.

### Upgrade notes
- A database migration (read log table) runs automatically at first start.

## [1.0.17] - 2026-12-16

### Added
- Many more preview device sizes: Xiaomi/Redmi/POCO, Oppo, Huawei, Motorola, OnePlus, Realme, Honor, Nothing, Vivo, Sony, HMD, Fairphone, Lenovo, ZTE, TCL, Tecno, Infinix, Asus, Pixel Fold and other foldables.
- The selected preview device is remembered across page refresh (other messages open with Normal).

### Fixed
- Light mode applies immediately in the dark theme for plain-text and HTML messages, without reload; `prefers-color-scheme` queries in HTML messages are pinned so Light and Dark behave as selected.

## [1.0.16] - 2026-12-15

### Added
- Message preview (ADR-087): colour scheme modes Auto / Light / Dark (remembered), device sizes list, zoom and rotate (scroll position kept).

### Changed
- Plain-text messages use the same preview with a simplified toolbar; the separate plain-text view was removed.
- Wider splitter hit area between message list and preview.

### Fixed
- Forced dark mode in the preview now really works.

## [1.0.15] - 2026-12-15

### Added
- `PUT /api/messages` accepts Outlook `.msg` files in addition to `.eml` and lets you choose the target folder (ADR-086). See `docs/api-send-import-bulk.md`.

### Changed
- CSRF regression tests for send and import endpoints (no behaviour change); documentation updates.

## [1.0.14] - 2026-12-15

### Added
- HTML preview colour modes per message: Auto, Auto (force dark), Light, Dark.
- CI checks for vulnerable NuGet packages.

### Changed
- MSI wizard prerequisites page names the program and PID holding a busy port; PowerShell 7 (`pwsh`) detection is more reliable.
- Dependency updates: MailKit/MimeKit 5.1.0, EF Core and ASP.NET 11.0.1, other NuGet and npm packages.
- Ported from upstream smtp4dev: `no-store` cache headers for message content and `/api`, limits on SMTP line length and DATA size, more punycode tests.

### Fixed
- The theme no longer flips between reloads (stored once in client settings).

## [1.0.13] - 2026-12-15

### Breaking changes
- **External API access requires API tokens.** Scripts and integrations calling the API with a login cookie now get `401`. Non-browser clients must send an API token (created in the panel under API tokens). `ServerOptions:RequireApiTokenForExternalClients` is `true` by default; set it to `false` only as a temporary compatibility measure. The panel (browser sessions) is not affected. Switch automation to tokens before upgrading.

### Added
- An API token acts within its owner's scope; OpenAPI/Swagger and the API Browser are filtered per user.
- Audit event `message.admin_read` when an administrator reads another user's message.

### Fixed
- No flash of the default app name on refresh (branding is cached in the browser).

## [1.0.12] - 2026-12-15

### Fixed
- The chosen theme (Cream, White or dark) is honoured by the start-up splash script, so reload no longer flashes black.

## [1.0.11] - 2026-12-14

### Added
- Settings dialog with grouped side navigation, a select on narrow screens (ADR-080).
- Cream light theme, default; *Cream* or *White* selectable in *Settings > Client* (ADR-081).
- Refreshed Wiki screenshots generated from the real application.

### Changed
- Remaining Polish UI, API and CLI messages translated to English.

### Fixed
- Passkeys settings panel layout.

## [1.0.10] - 2026-12-13

### Added
- Global passkey requirement (ADR-078): *Settings > Passkeys* switch for all local users with the User role (global switch **or** per-account flag). Turning it on ends open web sessions of local non-administrators. Administrators, Entra accounts, API tokens and IMAP/POP3/SMTP are never subject to it.
- Default mailbox is a field of the account (ADR-079). Legacy `ServerOptions.Users` entries can be listed and imported as User accounts (`GET api/admin/legacy-users`, `POST api/admin/legacy-users/import`).

### Changed
- *Settings > Users* tab removed (duplicated *Access > Users*). `ServerOptions.Users`, `--user=` and environment variables still work. *Require Authentication* no longer needs an entry of the old list.

### Fixed
- Quotes in a diagnostics warning text.

### Upgrade notes
- Migration adds the `DefaultMailbox` column and the passkey settings table.

## [1.0.9] - 2026-12-13

### Added
- Passkey (WebAuthn) second factor for local non-administrator accounts (ADR-076). Device-bound passkeys only by default (`Passkeys:RequireDeviceBound`); administrators can reset passkeys. Needs HTTPS or `localhost`; pin with `Passkeys:RpId` / `Passkeys:Origins`.
- API token settings (ADR-077): token length 64-128 (default 64), expiry default and maximum capped at 365 days; administrators see, revoke and reset tokens of all users (audited).

### Changed
- Settings consolidated (ADR-075): Listeners, TLS certificate, Entra ID, Branding, Export access and Relay rules are tabs of Settings; *Access* and *Monitoring* menus open on hover.
- Pane widths are remembered per user.

### Fixed
- CI: tag and release runs no longer cancel each other.

## [1.0.8] - 2026-12-13

### Breaking changes
- **Uninstall removes everything by default** (ADR-072): service, firewall rules, event source, registry key, program and data directories (database, accounts, messages, settings, branding, uploaded certificate) and the TLS certificate imported from the PFX with its private key. Irreversible. Keep data with `msiexec /x ... /qn KEEP_DATA=1`, by unticking *Remove all data, branding and certificates* in the Remove wizard, or `uninstall-service.ps1 -KeepData`. `REMOVE_DATA` / `-RemoveData` are deprecated no-ops. Upgrades never remove data.

### Added
- Several Microsoft Entra ID tenants (ADR-073); see `docs/entra-id.md`.
- Administrator tabs grouped in three drop-down menus.
- MSI wizard shows "Zaktualizuj" (Update) instead of "Zainstaluj" when an older version is installed.

### Changed
- Message preview pane defaults to 50% of window width.

### Fixed
- False "Settings are locked" (HTTP 409) caused by a transient sharing violation.

## [1.0.7] - 2026-12-12

### Added
- Instance branding: custom name and logo in the admin panel (ADR-069).
- IMAP `AUTHENTICATE PLAIN` and `ImapTlsMode` (STARTTLS/implicit TLS) for the default IMAP listener; bad credentials are rejected with `NO`.
- API Browser: copy-ready snippets with an API token placeholder; User groups and Object groups as own admin tabs.
- Wiki describing every function, clients, install and REST reference, with whole-wiki search.

### Changed
- Web panel HTTPS defaults to port 443; the MSI checks that 443 is free (ADR-068).

## [1.0.6] - 2026-12-12

### Changed
- The first administrator's login is fixed to `admin` and read-only in the installer wizard (ADR-067).

### Fixed
- Flaky PDF export test; regression test for PDF stream stripping.

## [1.0.5] - 2026-12-12

### Fixed
- Windows package and MSI are published self-contained, fixing error FAKESMTP-25023 on machines without a matching .NET 11 patch.

## [1.0.4] - 2026-12-12

First feature-complete multi-user release after 1.0.3.

### Added
- Web panel served over HTTPS on the server TLS certificate, with HTTP-to-HTTPS redirect (ADR-052).
- User groups with effective permissions (ADR-053); access rules owned by user groups (ADR-056); object groups of IPs, CIDRs, e-mails and domains (ADR-055); text expression rules with sample-data test (ADR-054); relay conditions as expressions with object groups (ADR-057).
- Per-user folders, read state, move/copy/trash and individual delete (ADR-058); IMAP and POP3 on per-user folders (ADR-059); per-user mail rules and message context menu (ADR-060).
- EML/MSG import with explicit access grants and EML/MSG download (ADR-061); attachments endpoint and per-user unread filter (ADR-062).
- Microsoft Entra ID sign-in (OIDC code flow with PKCE), object-id links, local-login policy (ADR-063).
- Export jobs (ADR-064): CSV, XLSX, EML, MSG, PDF (embedded font, combined or per-message ZIP, options) and PST (own [MS-PST] Unicode writer, verified with libpff in CI); `EXPORT_*` permissions and an *Export access* tab.
- API Browser and local Wiki with screenshots (ADR-065).
- Mark only selected messages read/unread; administrator can rename a login.
- Upgrade/rollback compatibility tests and final release reports (`docs/release-report-*.md`).

### Fixed
- `verify-installation` understands the HTTP-to-HTTPS redirect; MSI exit dialog text shortened (ICE03 warning).

## [1.0.3] - 2026-12-07

### Fixed
- Updating an existing installation no longer turns IMAP/POP3 off when the settings file has no port key.

## [1.0.2] - 2026-12-07

### Fixed
- MSI installer error 2856 when re-checking required components; typed arguments for the Windows Installer COM check in `build-msi.ps1`.

## [1.0.1] - 2026-12-07

### Added
- TLS certificate from a PFX file in the installer; certificate replacement (PFX) in the admin panel.
- Administrator-defined relay rules, no defaults (ADR-048).
- Features taken from upstream smtp4dev (ADR-049): Reply-To, multi-select, preview colours, sending via the API, import to a folder.

### Changed
- MSI is built with WiX 7 compiled from the source copy in `third_party/wix` (ADR-051).
- Documentation and README are English-only (ADR-050).
- Dependency refresh: Vite 8, TypeScript 6, MailKit/MimeKit 5, xunit v3, Terminal.Gui 2.6, Playwright 1.65, Jint 4.18, Pester 6, PSScriptAnalyzer 1.25.
- CI: shorter runs, time limits for smoke and MSI tests, the zip and MSI are attached to releases published by hand.

### Fixed
- "Waiting for service" warnings from the installer.

## [1.0.0] - 2026-12-05

First release of the Huherko FakeSMTP fork of rnwood/smtp4dev (renamed from smtp4dev, ADR-045; license and attribution kept).

### Added
- Multi-user access control: roles (Administrator, User), message ACL with access rules and rule groups, scoped API, notifications and mailboxes (BCC recipients hidden from users).
- Server-side sessions with logout invalidation; admin recovery from the command line; SMTP AUTH with database accounts (ADR-040); API tokens with Bearer authentication (ADR-042).
- Search with filters, sorting and paging (ADR-024).
- External relay and delivery blocked until an administrator enables it (ADR-022).
- Sandboxed, server-side sanitised HTML preview.
- Additional SMTP, IMAP and POP3 listeners managed by administrators with validation and rollback; warnings for IMAP/POP3 accepting passwords without TLS.
- Audit log in the database with retention, and diagnostics (ADR-033, ADR-034).
- Windows: MSI installer with wizard and silent install (Intune/GPO/SCCM), service under a virtual account, firewall rules, PowerShell 7 scripts, win-x64 package; GitHub release with the package for `fork-v*` tags.
- Branding Huherko FakeSMTP (ADR-044); Windows manual test checklist.

### Changed
- Built on .NET 11.
