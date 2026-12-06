# GAP-ANALYSIS: smtp4dev → a controlled, multi-user mail sink

Baseline: upstream `rnwood/smtp4dev`, branch `master`, commit `efbf4b29` (2026-11-21), `git describe`: `3.17.0-ci20261121105-1-gefbf4b29`, last stable release `3.16.1`. Stack: .NET 10, ASP.NET Core, EF Core + SQLite, Vue 3 + Element Plus + Vite, MailKit/MimeKit, its own SMTP library (`smtpserver/Rnwood.SmtpServer`), IMAP on a LumiSoft fork (`imapserver/New.LumiSoft.Net`), its own POP3 server (`Huherko.FakeSmtp/Server/Pop3`).

The analysis was done by reading the code. The build and tests were NOT run in stage 0 (no .NET SDK in the analysis environment); the test baseline is the goal of stage 1.

## Decision category legend

| Code | Meaning |
|---|---|
| **K** | Exists, only needs configuring |
| **R** | Exists, but needs extending |
| **N** | Does not exist and has to be added |
| **W** | Exists, but must be off or restricted by default |

## Key findings (summary)

1. **Web/API authorization is binary.** `UserValidationService` + `AspNetCore.Authentication.Basic`; one `FallbackPolicy` "signed in or `WebAuthenticationRequired=false`". No roles, no per-message ACL. By default `WebAuthenticationRequired=false`, so the whole UI and API are public.
2. **Users live in the configuration (`ServerOptions.Users`) with plain-text passwords** and are compared with `==`. `GET /api/server` returns the `Users` list with the passwords, and `RelayPassword`, to every signed-in user.
3. **POP3 `PASS` accepts any password** (`Server/Pop3/CommandHandlers/PassCommand.cs`): a non-empty login is enough. The mailbox is chosen from `Users[].DefaultMailbox` only when `AuthenticationRequired=true`.
4. **IMAP `FETCH` looks messages up by ID in `GetAllMessages()`** without checking the session's mailbox (`SessionHandler.Session_Fetch`). IMAP LOGIN compares plain text, and with `AuthenticationRequired=false` lets anyone in.
5. **Isolation exists only at the "Mailbox" level** (routing rules in `MailboxRouter` by RCPT, headers, source, SMTP AUTH user). A message matching several mailboxes is **copied** (a separate `Message` row per mailbox). The Web UI lets you choose any mailbox with the `mailboxName` parameter.
6. **The data needed for ACL rules is partly ephemeral:** `Message.From` = envelope MAIL FROM, `Message.To` = all RCPT (a comma-joined string), `DeliveredTo` = the RCPT matched to the mailbox. The client IP is only in `Session.ClientAddress`, the `Message → Session` relation has `OnDelete(SetNull)`, and sessions are trimmed (`NumberOfSessionsToKeep=100`). **There is no listener information** (local port): the SMTP library does not expose `LocalEndPoint` in `ISession`.
7. **One port per protocol.** `ServerOptions.Port/ImapPort/Pop3Port` + a shared `BindAddress`/`AllowRemoteConnections`. Changing settings = `Stop()` → `TryStart()` with no rollback.
8. **Relay/compose/reply exist** (`RelayOptions`, `/api/messages/{id}/relay`, `/send`, `/{id}/reply`, `AutomaticEmails`, `AutomaticRelayExpression`). By default `RelayOptions.SmtpServer=""` → relay inactive, but any signed-in user can configure it through `POST /api/server`.
9. **HTML:** client-side `sanitize-html` sanitization (img only `cid:`/`data:`), but `iframe` without the `sandbox` attribute, the `style` attribute and the `<style>` tag allowed (CSS `url()` can load remote resources), the "Disable (DANGER!)" button available to everyone, and the server returns raw HTML.
10. **SignalR `NotificationsHub` broadcasts to `Clients.All`** mailbox names, session events and server logs: a metadata leak.
11. **A Windows Service exists** (`--install-service`/`--uninstall-service`, `WindowsServiceManager` through P/Invoke `CreateService`, `UseWindowsService`). No PS scripts, firewall, service account or admin bootstrap.
12. **TLS from the Windows Certificate Store exists** (`TlsCertificateStoreThumbprint`, `CertificateHelper.LoadCertificateWithThumbprint`, a `HasPrivateKey` check). No certificate picker UI.

## Requirements table

| # | Requirement | Existing smtp4dev capability | Relevant files | Decision | Required change | Risk | Tests |
|---|---|---|---|---|---|---|---|
| **Mode of operation** |||||||
| 1 | SMTP on configurable ports (many listeners: 25, 1025, 2525) | One SMTP listener (`ServerOptions.Port`, `BindAddress`), IPv4/IPv6 dual-mode | `Server/FakeSmtpServer.cs` (`TryStart`, `CreateServerOptions`), `smtpserver/Rnwood.SmtpServer/SmtpServer.cs`, `ServerOptionsBuilder.cs` | R | A list of listeners (entity/configuration), many `SmtpServer` instances, the listener identifier passed to the session | Medium: FakeSmtpServer assumes one instance (`smtpServer`, `ListeningEndpoints`) | Unit: start 2 listeners; E2E: send to 2 ports |
| 2 | No automatic relay/delivery to the Internet | Relay active only when `RelayOptions.SmtpServer` is non-empty; `AutomaticEmails`/`AutomaticRelayExpression` | `Server/Settings/RelayOptions.cs`, `FakeSmtpServer.TryRelayMessage`, `ProcessMessage`, `appsettings.json` | W | Flag `ExternalRelayEnabled=false` (a hard block in `TryRelayMessage` and the `SmtpClient` factory), configuration for the Administrator only | Low | Unit: relay blocked even with SmtpServer set |
| 3 | Relay/compose/forward off by default and unavailable to User | `/relay`, `/send`, `/{id}/reply`, UI `messagecompose.vue`, buttons in `messageview.vue` (`isRelayAvailable`) | `Controllers/MessagesController.cs`, `ClientApp/src/components/messageview.vue`, `messagecompose.vue` | W | Policy `[Authorize(Policy="Admin")]` + a feature flag; hiding in the UI | Low | API: User → 403; Admin with flag OFF → 403/409 |
| 4 | Preserve RAW MIME/EML | `Message.Data` (RAW bytes), `/raw`, `/download` | `DbModel/Message.cs`, `Server/MessageConverter.cs`, `MessagesController` | K | none (ACL only) | Low | Existing tests + an ACL test |
| 5 | Envelope MAIL FROM and all RCPT TO | `Message.From` = MAIL FROM, `Message.To` = all RCPT (string), `DeliveredTo` = RCPT for the mailbox | `MessageConverter.ConvertAsync`, `FakeSmtpServer.ProcessMessage` | R | Structured fields: `EnvelopeFrom`, a `MessageRecipient` table (address, normalized, delivered flag), needed for an indexed ACL | Medium: a migration + backfill from the existing strings; Punycode decoding | Converter unit tests; a migration test (`DBMigrations`) |
| 6 | SMTP session data | `Session` (Log, ClientAddress, ClientName, dates, errors) | `DbModel/Session.cs`, `FakeSmtpServer.OnSessionStarted/Completed`, `SessionsController` | R | Denormalize `ClientAddress`, `ClientName`, `ListenerId`, `LocalEndpoint`, `AuthenticatedUser` onto `Message` (a session can be trimmed → `SetNull`) | Medium | Unit: ACL SOURCE_IP works after the session is deleted |
| **Administrator panel / identity** |||||||
| 7 | The web panel requires sign-in | `WebAuthenticationRequired` (default false), Basic Auth (browser popup) | `Startup.cs` (`AddAuthentication`, `FallbackPolicy`), `UserValidationService.cs` | R | Cookie auth + a sign-in page; `RequireAuthenticatedUser` always (no flag); Basic only optionally for the API | High: E2E and the Vue client assume no/Basic auth; SignalR | E2E: unauthenticated → 401/redirect for UI, API, hub, swagger |
| 8 | First admin at installation/first start, no default password | None | none | N | `BootstrapService`: CLI `--bootstrap-admin` (password from stdin/SecureString), web `/setup` only from loopback or with a one-time token; permanent closing (a DB flag) | High (security) | Unit: setup closed after the 1st admin; from a remote address without a token → 403 |
| 9 | Hashed passwords, not in plain text/logs/history | Plain-text passwords in `ServerOptions.Users`, compared with `==`, exposed by `GET /api/server` | `Server/Settings/UserOptions.cs`, `UserValidationService.cs`, `Controllers/ServerController.cs` (l. 68, 98, 115), `Imap/SessionHandler.Session_Login`, `Pop3/PassCommand.cs` | R+W | Users in the DB with `PasswordHasher<T>` (ASP.NET Core Identity, PBKDF2); remove passwords from the API; `Users` in the configuration → legacy/import mode, off by default | High | Hashing unit tests; a test that `/api/server` returns no passwords |
| 10 | Admin sees all messages | Everyone sees everything (within the selected mailbox) | `MessagesController`, `MessagesRepository` | R | The Administrator role = scope "all" in `MessageAccessService` | Low | Unit |
| 11 | Admin: users/roles/rules/listeners/TLS/retention/logs/settings | Partly: `settingsdialog.vue` + `POST /api/server` (ports, TLS, users, mailboxes, numeric retention), available to every signed-in user | `Controllers/ServerController.cs`, `ClientApp/src/components/settingsdialog.vue`, `ServerLogController.cs` | R | An Admin policy on `ServerController`, `ServerLogController`, `SessionsController`; new admin controllers | Medium | API: User → 403 on all admin endpoints |
| 12 | Admin sees the SMTP session and full headers, downloads EML/attachments | Exists (tabs, `/download`, `/part/{id}/content`) | `MessagesController`, `sessionview.vue`, `messageview*.vue` | K | none (ACL) | Low | none |
| **Users and roles** |||||||
| 13 | Roles Administrator, User | No roles | none | N | Entities `AppUser`, `Role` (or an enum) in `FakeSmtpDbContext` + a migration | Medium | Unit + migration |
| 14 | CRUD, enable/disable, password reset, change own password, force change | Editing the `Users` list in the settings (plain text) | `settingsdialog.vue`, `ServerController` | N | `UsersController` (admin), `AccountController` (self), the `MustChangePassword` flag, `SecurityStamp` for invalidating sessions | Medium | API + E2E |
| 15 | A User uses the Web UI, IMAP, POP3 only within their scope | Web: any mailbox; IMAP/POP3: `DefaultMailbox` from the configuration | `Imap/SessionHandler.GetMailboxName`, `Pop3/*Command.cs` | R | Shared authentication (DB users) for Web/IMAP/POP3 + `MessageAccessService` | High | E2E IMAP/POP3 for 2 users |
| **Central authorization** |||||||
| 16 | `MessageAccessService` used by Web/API/IMAP/POP3/RAW/headers/attachments/search/statistics | None; `IMessagesRepository` returns `IQueryable<Message>` per mailbox/folder | `Data/IMessagesRepository.cs`, `Data/MessagesRepository.cs` | N | `IMessageAccessService.ApplyScope(IQueryable<Message>, principal)` → `Expression<Func<Message,bool>>` (LinqKit is already in the project); the repository takes a scope; one `GetAuthorizedMessage(id)` path | High: every access point must go through the service | Matrix tests: rule × channel (Web/API/IMAP/POP3) |
| 17 | Rule RECIPIENT_EMAIL (envelope RCPT) | Mailbox routing by `Recipients` (glob/regex) | `Server/MailboxRouter.cs`, `MailboxOptions` | R | An ACL rule on `MessageRecipient.Address` (needs #5) | Medium | Unit |
| 18 | ENVELOPE_SENDER (MAIL FROM) | `Message.From` | `DbModel/Message.cs` | R | A normalized column + an index | Low | Unit |
| 19 | HEADER_FROM | Only in `Data`/`MimeMetadata` (JSON) | `MimeProcessingService`, `MimeMetadata.cs` | N | A `HeaderFrom` column (+ domain) filled on receipt + backfill | Medium | Unit |
| 20 | SENDER_DOMAIN | None | none | N | A column `EnvelopeFromDomain`/`HeaderFromDomain` | Low | Unit |
| 21 | SOURCE_IP / SOURCE_IP_SUBNET | `Session.ClientAddress` (string), the `SourceFilters` filter in routing (wildcard/regex on IP/hostname) | `MailboxRouter`, `FakeSmtpServer` | R | `Message.ClientAddress` (normalized, IPv4-mapped IPv6 → IPv4); CIDR matching is hard in SQLite SQL, so also store a numeric/bytes form or filter in two steps | High: CIDR matching "close to the query" in SQLite | Unit CIDR IPv4/IPv6 |
| 22 | SMTP_LISTENER | None (the library does not pass the local port) | `smtpserver/.../ISession.cs`, `AbstractSession.cs`, `SmtpServer.cs` | N | Add `LocalEndPoint` to the session in the library (an upstreamable change) + `Message.ListenerId` | Medium: a change in a shared library | Library unit + integration |
| 23 | OR rules, a model ready for AND/OR | none | none | N | Entities `AccessRule` (Type, Value, UserId, GroupId?) + `AccessRuleGroup` (operator); in v1 one OR group | Low | Expression composition unit tests |
| 24 | Server-side enforcement, close to the DB query; no IDOR | Fetch by `Guid` without a check (`TryGetMessageById`); IMAP FETCH by ID from `GetAllMessages()` | `MessagesController.GetDbMessage`, `Imap/SessionHandler.Session_Fetch`, `Pop3/*` | N | All reads by ID through `scope.Where(m => m.Id == id)`; no access = 404 (not 403) | High | IDOR tests for every `{id}` endpoint |
| **Search** |||||||
| 25 | Order scope → search → sort → paging | `GetSummaries`: mailbox/folder → `OrderBy` → `Where(search)` → `GetPaged` | `MessagesController.GetSummaries`, `ApiModel/IQueryableExtensions.cs` | R | Put the scope first; `PagedResult.RowCount` counted after the scope | Low | Unit: counters do not reveal other people's messages |
| 26 | Basic Search From/To/Subject/Message-ID | One `searchTerms` field (Subject, From, To, MimeMetadata, BodyText, `ToLower().Contains`) | `MessagesController.GetSummaries`, `messagelist.vue` | R | Structured parameters + a `MessageIdHeader` column | Low | Unit |
| 27 | Advanced Search (dates, Cc, Source IP, Listener, Has Attachments, MAIL FROM, RCPT TO) | `ReceivedDate`, `AttachmentCount` exist; the rest do not | as above | N | A new query object `MessageSearchQuery`, an advanced UI | Medium | Unit + E2E |
| 28 | No disclosure of counts/hints/statistics outside the ACL | `GET /api/mailboxes` returns all mailboxes; SignalR `Clients.All` sends mailbox names; `/api/messages/new` | `MailboxesController`, `Hubs/NotificationsHub.cs` | R | Filtered mailboxes; SignalR: groups per user/role, payload without details | Medium | Hub test: user B does not get mailbox A's events |
| **Message panel** |||||||
| 29 | Tabs MESSAGE/TEXT/HTML/HEADERS/RAW/ATTACHMENTS/SMTP SESSION | All exist (`messageview*.vue`, `headers.vue`, `messagesource.vue`, `sessionview.vue`) | `ClientApp/src/components/` | K/R | An SMTP SESSION tab in the message view (today sessions are a separate view), from denormalized data | Low | E2E |
| 30 | HTML untrusted: no JS, no iframe, no remote content | Client-side `sanitize-html`, img only cid/data; `iframe` without `sandbox`; `style` allowed; a button that turns sanitization off for everyone; `DisableMessageSanitisation` | `messageviewhtml.vue`, `MessagesController.GetMessageHtml`, `ServerOptions.DisableMessageSanitisation` | R+W | `sandbox=""` (no allow-scripts/allow-same-origin), CSP for `/html` responses (`default-src 'none'; img-src data: 'self'; style-src 'unsafe-inline'`), CSS `url()` sanitization, the button for Admin only | Medium | CSP/sandbox test; E2E with HTML containing `<script>`, `<iframe>`, `url(http://...)` |
| 31 | Attachments/RAW/EML under the same ACL | The endpoints `part/{partid}/*`, `/raw`, `/source`, `/download` all go through `GetMessage(id)` | `MessagesController` | R | The shared `GetAuthorizedMessage` | Low (one point) | IDOR tests |
| **Listeners** |||||||
| 32 | Managing SMTP/IMAP/POP3 listeners (Name, Protocol, IP, Port, Enabled, TLS, Status) | Single ports in `ServerOptions`, `IsRunning`/`Exception` status in `ApiModel.Server` | `FakeSmtpServer`, `ImapServer`, `Pop3/Pop3Server`, `ServerController` | N | A `Listener` entity in the DB, a `ListenerManager` managing instances; the `ServerOptions` settings as defaults/seed | High: three different server implementations | Integration per protocol |
| 33 | Validation of local IP/wildcard, port 1-65535, conflict, bind() | `IPAddress.TryParse(BindAddress)`; a start error is logged | as above | N | `ListenerValidator` (NetworkInterface.GetAllNetworkInterfaces, a `Socket.Bind` test) | Medium | Unit |
| 34 | Transactional validate → start new → stop old → persist, rollback | `OnServerOptionsChanged`: Stop → TryStart, no rollback | `FakeSmtpServer.OnServerOptionsChanged`, `ImapServer`, `Pop3Server` | N | A new flow in `ListenerManager`; mind a change of only the IP on the same port (bind conflict), which needs a stop→start→rollback path | High | Unit with a busy port |
| **Windows / installation** |||||||
| 35 | Windows Service | `--install-service`, `--uninstall-service`, `--service`, `UseWindowsService`, an EventLog sink | `Program.cs`, `WindowsServiceManager.cs` | K/R | Use the existing; add parameters (service account, data directory) | Low | Manual/CI Windows |
| 36 | `install-service.ps1`, `uninstall-service.ps1`, `verify-installation.ps1` | None (there is `sendtestemail.ps1`) | none | N | Scripts in `deploy/windows/` calling the exe; the admin password through `Read-Host -AsSecureString` → the process's stdin | Medium: the password must not be passed in arguments | Pester (optional) |
| 37 | Windows Firewall rules (no Any/Any) | None | none | N | `New-NetFirewallRule` per listener, `-Program` + `-LocalPort` + `-RemoteAddress` | Low | verify-installation.ps1 |
| **TLS** |||||||
| 38 | TLS for SMTP/IMAP/POP3 | `TlsMode` (None/ImplicitTls/StartTls), `Pop3TlsMode`, a certificate from a PEM/PFX file, from the Store by thumbprint, self-signed | `Server/CertificateHelper.cs`, `SSCertGenerator.cs`, `TlsMode.cs` | K | Configuration per listener (after #32) | Low | Existing `CertificateHelper` tests |
| 39 | A UI to choose a certificate from the Store (Subject, Issuer, Thumbprint, Expiration, HasPrivateKey) | Only a thumbprint text field in the configuration | `CertificateHelper.LoadCertificateWithThumbprint` | N | A `CertificatesController` (admin, Windows only) listing `LocalMachine\My`; `HasPrivateKey` validation | Low | Unit (mock store) |
| **Audit and retention** |||||||
| 40 | Audit Log | None (there is Serilog + the in-memory `ServerLogService`) | `Service/ServerLogService.cs` | N | An `AuditEvent` entity + `IAuditService`; never logs passwords/tokens | Medium | Unit: no password in the payload |
| 41 | Retention: forever/30-365/custom, space limit, warning/delete oldest | Numeric only: `NumberOfMessagesToKeep` (default 100!) and `NumberOfSessionsToKeep` per mailbox | `FakeSmtpServer.TrimMessages`, `appsettings.json` | R+W | A new policy (age, size, mode); turn `NumberOfMessagesToKeep` off by default (0 = no limit); today it deletes data after 100 messages | High (data loss with the current defaults) | Retention unit tests |
| **Secure defaults** |||||||
| 42 | External Relay OFF / External Delivery OFF | `RelayOptions.SmtpServer=""` | `appsettings.json`, `RelayOptions.cs` | W | A hard flag (#2) | Low | Unit |
| 43 | Anonymous IMAP OFF / Anonymous POP3 OFF | IMAP: anonymous when `AuthenticationRequired=false` (the default); POP3: any login with any password | `Imap/SessionHandler.Session_Login`, `Pop3/PassCommand.cs` | W | Authentication of a user from the DB always required; separate flags `ImapAnonymousAllowed`, `Pop3AnonymousAllowed` = false | High: changes upstream E2E behaviour | E2E IMAP/POP3 |
| 44 | POP3 DELE OFF | `DeleCommand` really deletes from the DB (`DeleteMessage`) | `Pop3/CommandHandlers/DeleCommand.cs`, `QuitCommand.cs` | W | Flag `Pop3DeleteEnabled=false` → DELE only marks in the session, without deleting | Low | Unit |
| 45 | Remote HTML / JS in e-mail BLOCKED | Partly (#30) | as above | R | as above | Medium | as above |
| 46 | Admin Web Binding = 127.0.0.1 | `Urls` = `http://localhost:5000` (localhost may also mean ::1) | `appsettings.json`, `Program.cs` | K | Set `http://127.0.0.1:5000` in the distribution defaults | Low | none |
| 47 | Max Message Size 50 MB | `MaxMessageSize` (null = no limit), announced in SIZE | `ServerOptions.MaxMessageSize`, `FakeSmtpServer` | K | Default 52428800 in the distribution | Low | Existing SIZE tests |
| 48 | SMTP `AllowRemoteConnections=true` by default | Listens on all interfaces by default | `appsettings.json` | K | Keep it for SMTP (a mail sink), but IMAP/POP3 require auth | Low | none |

## Existing functions that we restrict (category W): a summary

| Function | Upstream state | Target |
|---|---|---|
| Manual relay (`/relay`) | Any signed-in user, when configured | Admin only + the `ExternalRelayEnabled` flag (OFF) |
| Auto-relay (`AutomaticEmails`, `AutomaticRelayExpression`) | Configurable by anyone | Admin only + the flag (OFF) |
| Compose/Send/Reply | Anyone, when relay is configured | Admin only + the flag (OFF) |
| Importing messages (`PUT /api/messages`), IMAP APPEND | Anyone | Admin (or User within their own scope: a decision in an ADR) |
| Delete / Delete All / Mark all read | Anyone, the whole mailbox | Admin; User: a decision in an ADR (by default no deleting) |
| Turning off HTML sanitization | Anyone (button + `DisableMessageSanitisation`) | Admin only |
| Editing server settings (`POST /api/server`) | Any signed-in user | Admin only |
| Server logs, sessions | Anyone | Admin (a User sees only the session of their own message) |
| Swagger UI `/api` | Any signed-in user | Signed-in (optionally Admin only) |
| JS scripts (Jint) in validation | Anyone (through settings) | Admin only |
| `RecreateDb`, `DeliverToStdout`, `ExitAfterMessages` | CLI | Unchanged (CLI = operator) |
| TUI (`--tui`) | Full local access | Unchanged (a local operator), to be documented |

## Map of small stages (proposal)

Each stage = a separate commit/series of commits, a build + component tests, an update of `PROJECT-STATE.md`.

| Stage | Scope | Main files | Completion criterion |
|---|---|---|---|
| 1 | Baseline: restore, build, upstream tests (`Huherko.FakeSmtp.Tests`, `Rnwood.SmtpServer.Tests`, `New.LumiSoft.Net.Tests`), record results and known flaky ones | `PROJECT-STATE.md` | A recorded list of passing/unstable tests |
| 2 | Characterization tests of the current gaps (a POP3 PASS test, IMAP FETCH by ID, `/api/server` exposes passwords), marked as expected to change | `Huherko.FakeSmtp.Tests/Server/Pop3`, `Controllers` | The tests document the state |
| 3a | Entities `AppUser`/`Role` + migration + `PasswordHasher` | `DbModel/`, `Data/FakeSmtpDbContext.cs`, `Migrations/` | Migration + unit |
| 3b | Admin bootstrap (CLI stdin + web `/setup` loopback/token), closing bootstrap | `Program.cs`, a new `Service/BootstrapService.cs`, a new controller | Unit + E2E |
| 3c | Cookie login/logout, `Admin`/`User` policies, an always-active `FallbackPolicy`, SignalR and Swagger protection | `Startup.cs`, `UserValidationService.cs`, ClientApp (login view, router guard) | E2E: no access without sign-in |
| 4 | Users/Roles API + admin UI, password change, `MustChangePassword`; remove passwords from `GET /api/server` | `Controllers/`, `ClientApp/src/components/` | API + E2E |
| 5a | Denormalization onto `Message`: `EnvelopeFrom`, `HeaderFrom`, domains, `ClientAddress`, `ListenerId`, `MessageIdHeader`; a `MessageRecipient` table; backfill | `DbModel/Message.cs`, `MessageConverter.cs`, `FakeSmtpServer.ProcessMessage`, a migration | Unit + a migration test |
| 5b | `LocalEndPoint` in the SMTP library session | `smtpserver/Rnwood.SmtpServer/*Session*.cs` | Library unit |
| 5c | `AccessRule` + `MessageAccessService` (expression builder, OR) | a new `Server/Access/` | Rule matrix tests |
| 6 | Wiring the ACL into `MessagesController` (all `{id}`), `MailboxesController`, `SessionsController`, SignalR | `Controllers/`, `Hubs/` | IDOR tests |
| 7 | Search with the ACL (basic/advanced), counters | `MessagesController.GetSummaries`, `messagelist.vue` | Unit + E2E |
| 8 | IMAP: login from the DB, a virtual view per ACL, FETCH through the scope | `Server/Imap/SessionHandler.cs`, `ImapServer.cs` | E2E IMAP 2 users |
| 9 | POP3: a real PASS, ACL, `Pop3DeleteEnabled=false` | `Server/Pop3/CommandHandlers/*` | E2E POP3 |
| 10 | Administration UI (users, rules, settings, restricting relay/compose) | ClientApp | E2E |
| 11 | `ListenerManager` + validation + rollback | `Server/`, new entities | Integration |
| 12 | PS scripts, firewall, bootstrap in the installer | `deploy/windows/` | verify-installation.ps1 |
| 13 | A Store certificate UI | `CertificatesController`, ClientApp | Unit |
| 14 | Audit, retention, diagnostics | `Service/`, `FakeSmtpServer.TrimMessages` | Unit |
| 15 | Full regression + documentation | `docs/` | All tests green |
| 16 | Branding (UI/text only) | ClientApp, `appsettings.json` | License/attribution preserved |
