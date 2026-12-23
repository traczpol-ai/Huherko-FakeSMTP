# Administrator guide

This guide covers every administration function, visible to users with the Administrator role. Administrators see all messages, mailboxes, SMTP sessions and the server log. Installation is described in [Installation and configuration](#/wiki/install), mail program settings in [Mail clients](#/wiki/clients), the user functions in the [User guide](#/wiki/user).

## Tabs of the administrator

The administrator tabs are grouped in two drop-down menus next to **Messages**: **Access** (Users, User groups, Object groups) and **Monitoring** (Sessions, Server Log, Audit, Diagnostics). Point at the group name (or click it) and pick an entry; the group is highlighted and shows the open entry, for example *Monitoring: Audit*. Wiki and API browser stay as separate tabs. All server configuration is in one place: the **Settings** button (gear, top right). Besides the general, SMTP, IMAP, POP3, relay and mailbox settings it holds the tabs **Listeners**, **TLS certificate**, **Entra ID**, **Branding**, **Export access** and **Relay rules**. The old addresses (`#/listeners`, `#/relay-rules`, `#/tls-certificate`, `#/branding`) open Settings on that tab.

![Access menu](wiki/menu-access.png)

![Monitoring menu](wiki/menu-monitoring.png)

| Tab | Purpose | Section |
| --- | --- | --- |
| Messages | all messages, compose, relay, import | [Messages as administrator](#/wiki/admin?section=messages-as-administrator) |
| Wiki, API browser | this documentation and the API tool (visible to everybody) | [API guide](#/wiki/api) |
| Sessions | log of SMTP sessions | [Sessions and server log](#/wiki/admin?section=sessions-and-server-log) |
| Server Log | the application log | same |
| Users | accounts, access rules, tokens | [Users](#/wiki/admin?section=users) |
| User groups | groups, their permissions and rules | [User groups](#/wiki/admin?section=user-groups) |
| Object groups | reusable lists for rules | [Object groups](#/wiki/admin?section=object-groups) |
| Listeners | SMTP, IMAP and POP3 listeners | [Listeners](#/wiki/admin?section=listeners) |
| TLS certificate | server certificate and HTTPS of the panel | [TLS certificate and HTTPS](#/wiki/admin?section=tls-certificate-and-https) |
| Entra ID | Microsoft sign-in | [Microsoft Entra ID](#/wiki/admin?section=microsoft-entra-id) |
| Branding | own name and logo | [Branding](#/wiki/admin?section=branding) |
| Export access | EXPORT_* permissions | [Export permissions](#/wiki/admin?section=export-permissions) |
| Relay rules | what may leave the server | [Relay](#/wiki/admin?section=relay) |
| Audit | audit log | [Audit log](#/wiki/admin?section=audit-log) |
| Diagnostics | health and retention | [Diagnostics](#/wiki/admin?section=diagnostics) |

The server status in the header opens **Settings** (administrators only, see [Settings dialog](#/wiki/admin?section=settings-dialog)).

## First administrator

Until the database has an administrator the server is in bootstrap mode, which closes for good after the first administrator exists. Three ways to create it:

1. **Command line (recommended on a server):** `Huherko.FakeSmtp --bootstrap-admin --admin-user admin`. The password and its confirmation are read only from standard input (without echo when interactive). Passwords as arguments are rejected. Exit codes: 0 created, 1 invalid data, 2 bootstrap closed, 64 usage error.
2. **Setup page from the same computer:** `http://localhost:5000/setup`. The request must be local (loopback address, no proxy headers).
3. **Setup page remotely with a token:** type the one-time token from the file `bootstrap-token.txt` in the data directory into the form (never into the URL).

The Windows installer creates the administrator itself; its login is always `admin` and the password is the one you typed.

### Recovering administrator access

If no administrator can sign in, run on the server (same data directory as the service):

`Huherko.FakeSmtp --reset-admin-password --admin-user admin --baseappdatapath=<data directory>`

The password comes from standard input twice. The account becomes an active, unlocked administrator with that password (no forced change); if the login does not exist it is created. Its web sessions end and the audit log gets `user.admin_recovered`. This command is not available through the web interface or API, and the service does not need to be stopped.

## Users

The **Users** tab lists accounts with login, display name, role, status, permissions, access summary and last sign-in. The column **Sign-in** shows **Local password** or **Entra ID** (with "pending" until the first Microsoft sign-in). Buttons above the list: **New user** and **Refresh**. Per row: **Edit**, **Access rules**, **API tokens**, **Reset password**, **Reset passkeys** (shown when the account has passkeys), **Unlock** (shown for a locked account) and **Delete**.

### Requiring a passkey (phishing-resistant MFA)

**For everyone:** Settings (gear), tab **Passkeys**, switch **Require a passkey for all local users**. It applies to every enabled local account with the User role; the effective requirement is this switch **or** the per-user box below. Turning it on ends those users' open sessions (they sign in again with a passkey); users without a passkey see the setup page first. The tab shows read-only whether device-bound passkeys only are accepted and how many users still have no passkey. Administrators, Entra ID accounts and API tokens are exempt.

![Passkeys tab in Settings](wiki/passkeys.png)

**For one user:**

For a **local** account with the User role, **Edit** has the box **Require a passkey (phishing-resistant MFA) at sign in**. Saving it ends the user's open sessions. At the next sign in the user types the password and then confirms with a passkey (Windows Hello, Microsoft Authenticator, a password manager, a phone or a security key; the server accepts any authenticator that verifies the user with PIN or biometrics). A user with no passkey yet lands on a setup page and can do nothing else until one is registered. The list shows **Passkey required (n)**; **Reset passkeys** removes all passkeys of an account (lost device) and ends its sessions.

- Administrators are never required to use a passkey and cannot register one, so they cannot be locked out. Entra ID accounts do not use it.
- **API tokens keep working without MFA.** IMAP, POP3 and SMTP password sign-in are also unchanged.
- Needs HTTPS (or localhost). The passkey is bound to the host name used in the browser; for several names or a reverse proxy set `Passkeys:RpId` and `Passkeys:Origins`; Only device-bound passkeys are accepted by default (Windows Hello, Microsoft Authenticator on the phone, security keys; synced passkeys such as iCloud Keychain are refused and older ones stop working, the user registers a new one); `Passkeys:RequireDeviceBound=false` accepts synced ones too. Details: the repository page `docs/passkeys.md` and ADR-076.

### Creating and editing an account

1. Press **New user**. Choose **Authentication**: **Local (password)** or **Microsoft Entra ID**. Enter **Login**, **Display name**, **Role** (User or Administrator) and the permissions below.
   - For a local account give a **temporary password** with confirmation.
   - For an Entra ID account no password is set; optionally type the **Entra e-mail / UPN** (it defaults to the login, so an e-mail address can be used as the login). The account waits for the person's first Microsoft sign-in, is matched by that e-mail or UPN and is then bound to the person's immutable object ID. Entra ID must be configured in Settings > Entra ID for this to work.

![New user with Entra ID](wiki/new-user-entra.png)
2. Permissions for the User role (Administrators have everything): **Can mark messages as read**, **Can delete messages**, **Can see all recipients (incl. BCC)**.
3. Save. The user must change the password at the first sign-in.
4. **Edit** adds **Enabled** (a disabled account cannot sign in and sees nothing) and **Must change password at next sign in**.

Rules and protections:

- Passwords follow the policy: 12 to 256 characters, no trivial passwords or sequences, login not contained. The server never returns or logs passwords.
- Changing role, permissions, enabled state or password invalidates that user's sessions from the next request.
- You cannot change your own role, disable or delete yourself, nor demote, disable or delete the last active administrator. Keep a second administrator as a spare.
- **Reset password** sets a new temporary password (must be changed at next sign in).
- **Unlock** clears the lock-out that follows five failed sign-ins in a row (otherwise it ends after 5 minutes).
- All of this is written to the audit log (`user.created`, `user.updated`, `user.password_reset`, `user.unlocked`, `user.deleted`).

Permission meanings:

| Permission | Effect |
| --- | --- |
| Can mark messages as read | read/unread marking in the web UI and `\Seen` over IMAP |
| Can delete messages | the "Delete from server" function (permanent, for everybody; internally `DELETE_MESSAGE_FROM_SERVER`), `Clear`, and POP3 `DELE` when POP3 deletion is enabled. Ordinary per-user deletion to Deleted Items needs no permission. |
| Can see all recipients (incl. BCC) | show envelope recipients that are not in the To/Cc headers (BCC and other recipients) in list, view, search and sorting. Off by default. The permission also decides about a `Bcc` header in the message itself: without it the header is left out of the message view, the source, the download, the exports, IMAP and POP3 (the stored message is not changed). Give it to one user here, or to many through a user group. |

## User groups

Open the **User groups** tab. A group has a name, description, members, an **Enabled** flag and the same three permissions as an account. A user's effective permission is the account's flag **or** the flag of any enabled group they belong to. A disabled group grants nothing; removing a user from a group or deleting the group takes effect for new requests at once. Groups also take part in access rules (**Access rules** button of the group) and can receive export permissions. Audit actions are `user_group.*`.

## Access rules

A user with the User role sees **nothing** until rules grant it. The Administrator is not subject to rules. Rules only grant access; there is no "deny" and no `NOT`.

### Rule types

| Type | Value | Matches when |
| --- | --- | --- |
| `RECIPIENT_EMAIL` | `alice@company.com` | the address was an envelope recipient (RCPT TO) delivered to this copy of the message (BCC too) |
| `ENVELOPE_SENDER` | `robot@build.company.com` | the envelope sender (MAIL FROM) |
| `HEADER_FROM` | `ceo@company.com` | the first address of the From header |
| `SENDER_DOMAIN` | `company.com` or `@company.com` | the sender domain from the envelope or from the From header, without subdomains |
| `SOURCE_IP` | `192.0.2.10` | the IP address of the SMTP client |
| `SOURCE_IP_SUBNET` | `10.20.0.0/16` | the client IP is in the subnet (canonical form only; `10.20.1.7/16` is rejected with a hint) |
| `SMTP_LISTENER` | `2526` or `10.0.0.5:2526` | the message arrived on this port (and address) |

Values are normalised like message data (lower case, IDN shown in Unicode, IPv4-mapped IPv6 treated as IPv4). There are no wildcards or regular expressions. A value that does not exist in the message (an imported `.eml` has no real envelope) never matches rules of that type.

### The access rules dialog

Press **Access rules** on a user. The dialog has:

- a table of rules (Type, Value, Enabled, remove), **Add rule** and **Save rules**. This simple editor is one group of rules combined with OR. For SMTP_LISTENER you can pick a listener from a list.
- the **Expression editor** (see below) to write rules as text;
- a preview of what the user sees now: the number of messages, unread count, mailboxes and the newest messages. The preview uses the same filter as the real enforcement and also works for rules you are still editing.
- If another administrator changed the rules meanwhile you are told and can **Reload** (saving uses an expected-version check, HTTP 409 on conflict).

If the user's rules use AND groups or nesting, the table is read-only and the rules are edited as an expression or through the API.

### Expressions

Rules can be written as `TYPE = value`, combined with `AND`, `OR` and parentheses; AND binds stronger than OR:

```
(RECIPIENT_EMAIL = "alice@example.com" OR SENDER_DOMAIN = example.com) AND SOURCE_IP_SUBNET = 10.0.0.0/8
```

Values with special characters go in double quotes. An error shows its position and nothing is saved. **Validate and test** checks an expression against sample messages (envelope sender, From header, recipients, client IP, listener port) using the same matching code as the real filter and shows the normalised expression. **Apply expression** replaces all rules of the user. Nesting is limited to 4 levels.

### Object groups

The **Object groups** tab holds named lists reused in many rules: e-mail addresses, domains, or IP addresses and CIDR ranges (one kind per group, no duplicates). Refer to a group with `$name`, for example `RECIPIENT_EMAIL = $staff`, `SENDER_DOMAIN = $partners`, `SOURCE_IP = $office`. The kind must fit the rule type (`SMTP_LISTENER` cannot use groups). Changing a list applies to every rule using it at the next request. A group in use cannot be deleted or renamed. A missing or empty group matches nothing.

### Rules for user groups

The **Access rules** button of a user group edits expression rules for all members. A member sees a message when it matches their own rules **or** the rules of any enabled group they belong to.

### How scope works in each channel

| Channel | User | Administrator |
| --- | --- | --- |
| Web UI and API (session or token) | list, counters, search and folders only with messages in scope; anything else on an `{id}` endpoint answers 404 as if it did not exist | everything |
| IMAP | account from the database; the user's own folders | the `Default` mailbox as in upstream smtp4dev |
| POP3 | account from the database; the maildrop is the Inbox view at sign-in | the Inbox of the `Default` mailbox |
| Live updates (SignalR) | message events only for users whose scope includes the message; session and log events only for administrators | all |
| SMTP sessions, server log | no access | full |

## Messages as administrator

Administrators additionally have these message functions:

- **Compose**: write and send a new message (also Reply and Reply All on an open message). Sending leaves the server, so it needs relay to be on and a matching relay rule (see Relay). For Reply the To field uses the Reply-To header, or the sender when there is none.
- **Relay...** (message toolbar or list toolbar, also for several ticked messages): forward the message. An empty address field means the original recipients. Each message goes through the relay rules; the panel reports how many left, were blocked or failed.
- **Import to mailbox**: import `.eml` files into the selected mailbox and folder. The mailbox and folder must exist.
- Administrators see all mailboxes through the mailbox selector, can turn off HTML sanitising, and can use all export formats (except exporting another user's mailbox, which needs EXPORT_OTHER_USERS).

Mailboxes (upstream smtp4dev feature) decide **where** a copy of an incoming message is stored; the user's access rules decide **who** sees it. Mailboxes and their routing (by recipient, header or source) are configured in Settings, tab Mailboxes. Which mailbox mail goes to when it is sent with an account's SMTP login (and which mailbox an administrator sees over IMAP and POP3) is the account's **Default mailbox**, set in Access > Users, Edit. There is no separate list of SMTP users any more: SMTP, IMAP, POP3 and the panel all use the accounts of Access > Users. If the settings file still has the old `Users` entries, Access > Users shows a warning with an **Import legacy SMTP users** button that turns them into accounts (role User, passwords hashed, default mailbox kept); remove the entries from the file afterwards.

## Relay

By default Huherko FakeSMTP sends nothing out of itself. A message can leave only when **both** are true:

1. an administrator turned relay on (Settings, tab Message Relay, "Allow external relay and delivery"; saving asks for confirmation; the setting is `RelayOptions.Enabled`, default off);
2. the message matches a **relay rule** in the **Relay rules** tab.

There are no default rules. With no rules nothing leaves. This applies to automatic forwarding of received mail, manual relay, Reply and Compose, bulk relay and sending a ready `.eml`. The old upstream settings "Auto-Relay Recipients" and "Auto relay expression" are ignored (Settings > Relay rules shows a notice if they are set). The header of the page shows `External relay: OFF/ON`.

### Turning relay on

Settings, **Message Relay**: tick **Allow external relay and delivery**. The SMTP server is set in each relay rule (see below), not here. Command line `--relayenabled` or `RelayOptions__Enabled=true` locks the setting in the panel. Every on/off change is audited (`settings.relay.enabled_changed`).

### Relay rules

A rule has:

| Field | Meaning |
| --- | --- |
| Name | description |
| Enabled | a disabled rule is saved but does nothing |
| Action | **Forward** (send to the recipient), **Redirect** (send to given addresses instead), **Block** (do not send; an exception to rules below it) |
| Scope | **Automatic** (messages received over SMTP), **Manual** (Relay, Reply, Compose), **Both** |
| Target server | required for Forward and Redirect: IP or DNS name, port (default 25) and TLS mode (None, Auto, SslOnConnect, StartTls, StartTlsWhenAvailable) |
| Login, Password | optional, for that server (empty = no authentication). The password is never shown again; an empty field keeps it |
| Sender address | optional; replaces the sender (envelope and From) of automatically relayed messages. Empty = original sender |
| Conditions | at least one |

Condition types:

| Type | Compared with |
| --- | --- |
| `SENDER_EMAIL` | the envelope sender or the From header |
| `SENDER_DOMAIN` | the sender domain from the envelope or the From header |
| `RECIPIENT_EMAIL` | the recipient being decided |
| `RECIPIENT_DOMAIN` | the domain of that recipient |
| `SOURCE_IP` | the IP of the server that connected |
| `SOURCE_HOST` | the name given in HELO/EHLO |
| `RELAY_HOST` | any server name in the `Received` headers |
| `RELAY_IP` | any IP address in the `Received` headers |

Domains and names match exactly (`example.com`) or as subdomains (`*.example.com`, which does not match `example.com`). IP values are single addresses or CIDR subnets.

Instead of a list, a rule can hold an **expression** with AND, OR and parentheses, for example `SENDER_DOMAIN = corp.example AND (SOURCE_IP = 10.0.0.0/8 OR RECIPIENT_DOMAIN IN partners)`. `FIELD IN name` or `FIELD = $name` use object groups (email groups for sender/recipient address, domain groups for domains, IP groups for IPs). `NOT` is not supported. An earlier rule with the same conditions and scope that makes a later rule unreachable is marked with a warning.

### How the decision is made

1. For each recipient separately the rules are checked from top to bottom.
2. A rule matches when all condition **types** match; several conditions of the same type are alternatives.
3. The first enabled, matching rule with the right scope decides.
4. No matching rule: the message does not leave.

Manual sending is allowed only when every address matches a Forward rule with scope Manual or Both; otherwise the whole send is rejected (409 "Blocked by relay rules" with the list of addresses). New messages and replies have no sending server and no Received headers, so SOURCE_ and RELAY_ conditions never match them.

A rule's own target server is used **without authentication**; the login from Settings belongs to the server in Settings. Without a server in Settings, a message that matches a rule without own server does not leave (warning in the log; manual send ends with 409).

### Testing rules

Under the list, **Test rules** takes a sender, recipients, IP, EHLO name, `Received` headers and the mode (or a message id) and shows for each recipient the matching rule, the result and the server. It uses the rules on screen, even unsaved ones, and sends nothing. Saving replaces the whole list (order = checking order), checks an expected version (409 on conflict) and is audited (`settings.relay.rules_replaced`).

The `Received` headers, the EHLO name and the From header are set by the sender and can be forged; for trusted sources use `SOURCE_IP`.

### Sending ready messages and bulk relay

`POST /api/messages/send/raw` (a whole `.eml`) and `POST /api/messages/bulk/relay` use the same rules; with raw EML every sender (envelope, From, Sender) is checked separately. See the [REST API reference](#/wiki/reference).

## Listeners

A listener is protocol + address + port + TLS mode. The **Listeners** tab shows them with state (Running, Stopped, Disabled, Failed), the last error and the actual endpoints.

- **Default listeners** (one per protocol, marked "Settings", read-only) come from the settings: SMTP port and TLS mode, IMAP port (empty = off), POP3 port and mode, plus bind address and remote-connection flags. Change them in Settings, on the command line or with environment variables. The default SMTP cannot be turned off.
- **Additional listeners** are created in the tab: name (unique, up to 64 characters), protocol (SMTP, IMAP, POP3), address (IP literal: all `0.0.0.0` or `::`, loopback or an address of this machine, no host names), port 1 to 65535 (no conflict with another enabled listener; `0.0.0.0` conflicts with every address on that port), TLS (`None`, `StartTls`, `ImplicitTls`) and Enabled. All use the shared certificate (see next section).

Changes are safe: **Check** validates and does a trial bind without changing anything. Saving starts the new instance, stops the old one and then writes to the database; when the port is the same the old one is stopped first and restored if the new one fails. A start failure answers 409 with the reason (for example address in use) and the previous configuration keeps running. An expected-version check protects against two administrators editing at once.

IMAP with TLS on its own port is the recommended way to keep account passwords from travelling in clear text. The default IMAP and POP3 listeners have no TLS; a listener that accepts passwords without TLS from the network produces a warning in the startup log and in Diagnostics.

The `SMTP_LISTENER` access rule matches the port a message arrived on. The Windows service does not change the firewall by itself: after changing listeners run `update-firewall-rules.ps1`. Changing server settings restarts SMTP and IMAP; POP3 does not watch setting changes (restart it or the service).

## TLS certificate and HTTPS

The **TLS certificate** tab shows and replaces the certificate used by SMTP, IMAP and POP3 listeners with TLS and optionally by the panel itself.

**Current certificate**: source (uploaded in the panel, Windows certificate store, file from configuration, or a self-signed one generated by the program), subject, issuer, validity with days left, DNS names, SHA-1 and SHA-256 thumbprints, key type and length, the TLS modes of the default listeners, the host name and warnings (expired or expiring within 30 days, host name not in the certificate, self-signed, TLS off).

**Replacing it**: choose a `.pfx` or `.p12` file (certificate with private key, up to 256 KB) and type its password. **Check file** inspects without changing anything. **Use this certificate** saves and applies it; SMTP and IMAP restart with it in a few seconds (running sessions are cut), POP3 uses it for new connections. A file is rejected when it is not PKCS#12 or the password is wrong, has no private key, the key is not RSA 2048+ or ECDSA, the certificate is expired or not yet valid, or the key usage does not allow server authentication.

The password is used only to read the file. The certificate is stored without a password as `tls/uploaded-<thumbprint>.pfx` in the data directory, protected by the directory permissions (backups therefore contain the private key). **Remove uploaded certificate** returns to the previous source. Source order: uploaded in the panel, Windows store by thumbprint (what the installer sets), file from configuration, self-signed. The last action wins: a new PFX in the installer replaces a panel upload.

TLS must be switched on in Settings (SMTP and POP3 TLS mode) or on listeners for the certificate to take effect.

### HTTPS for the web panel

In the section **Web panel HTTPS** switch **HTTPS for the panel** on. If `Urls` has no `https://` address, enter one (for example `https://*:443`, the standard HTTPS port; the default of the installer); it is appended and needs a service restart. The server refuses when the certificate cannot be read, is expired or has no private key. **Redirect HTTP to HTTPS** (needs HTTPS on and an https address) answers `http://` requests with a redirect, without restart. To roll back switch HTTPS off or remove the uploaded certificate; if you are locked out set `ServerOptions:WebHttpsRedirect` to `false` in `appsettings.json` of the data directory. The first MSI installation with a PFX turns HTTPS and the redirect on by itself.

When settings are locked (`--locksettings`, `--nousersettings` or a read-only data directory) the tab is view-only.

## Microsoft Entra ID

Entra ID is used only to **authenticate**. Accounts are never created automatically and Entra groups or roles grant nothing; role, local groups and access rules stay local.

You can integrate **several Entra ID tenants**: each enabled tenant gets its own **Sign in with Microsoft** button on the login page and every account belongs to exactly one tenant.

![Entra ID tab in Settings](wiki/entra-settings.png)

Setup: in each Azure tenant register a single-tenant application with a **Web** redirect URI `https://<server>/api/account/entra/callback` (or enable public client flows if you use no secret; the flow always uses PKCE). In the **Entra ID** tab press **Add tenant** and fill **Name** (shown on the button), **Tenant ID**, **Client ID**, **Scopes** (`openid profile email`) and **Redirect URI**, tick **Enabled** and **Save**; **Test discovery** checks the tenant. A tenant can be edited, disabled or deleted (not while accounts are linked to it). An optional client secret of a tenant goes into the server configuration, matched by Tenant ID (`Entra__Tenants__0__TenantId` and `Entra__Tenants__0__ClientSecret`, then index 1, 2, ...); it is never stored in the database, shown or logged. The old single `Entra__ClientSecret` still applies to the first tenant, and an upgrade turns the former single configuration into the tenant "Default". **Password sign-in** can be turned off for ordinary users; administrators always keep it as an emergency way in. IMAP and POP3 keep using local passwords.

**Linking accounts**: choose a local user and the tenant, and enter the Entra UPN/e-mail, the object ID, or both, then **Link account**. A UPN-only link is pending until the first successful sign-in binds it to the immutable object ID. One Entra object links to one local account. The same object ID in another tenant is a different person. Sign-ins without a link, in a wrong tenant or for a disabled account are refused and audited (`auth.entra.login_denied`). **Unlink** removes a link. Settings, tenants and links are audited (`auth.entra.settings_updated`, `auth.entra.tenant_created`, `auth.entra.tenant_updated`, `auth.entra.tenant_deleted`, `auth.entra.link_set`, `auth.entra.link_removed`).

Not verified: sign-in against real Entra tenants (also with several at once) (the flow is covered by automated tests with a simulated identity provider).

## Export permissions

The **Export access** tab has one row per user and per group with checkboxes EML, MSG, CSV, XLSX, PDF, PST and OTHER_USERS (export another user's mailbox). Permissions add up across the user and their enabled groups. Existing accounts keep EML and MSG; everything else is off until granted. Administrators can use every format but still need OTHER_USERS to export another mailbox. Permissions are checked again while an export runs, so removing one stops a running job.

![Export access](wiki/exportaccess.png)

Settings (configuration, not in the panel): `ExportRetentionHours` (default 24), `ExportMaxMessages` (100000 per job) and `ExportMaxConcurrentJobs` (2). Files live in the `exports` folder of the data directory and are removed automatically. Global export templates are created by administrators in the export wizard (tick Global).

## Audit log

The **Audit** tab lists events (administrators only, read-only; the log is append-only). Filters: date range, category, event, outcome (Success, Failure, Denied), actor, target; columns Time, Event, Outcome, Actor, Target, Channel. Click a row for details (including the source IP). **CSV** exports the filtered list (up to 50,000 rows; the export itself is audited).

| Area | Events |
| --- | --- |
| Sign-in | `auth.login.succeeded`, `auth.login.failed`, `auth.login.locked`, `auth.lockout`, `auth.logout`, `auth.password.changed`, `auth.password.change_failed`, `auth.bootstrap.admin_created` |
| Users | `user.created`, `user.updated`, `user.password_reset`, `user.unlocked`, `user.deleted` |
| Access rules | `acl.rules.replaced` (added and removed rules) |
| Passkeys | `passkey.registered`, `passkey.registration_failed`, `passkey.removed`, `passkey.reset`, `passkey.login.succeeded`, `passkey.login.failed`, `settings.passkeys.updated` |
| API tokens | `api_token.created`, `api_token.revoked`, `api_token.denied`, `api_token.reset`, `settings.api_tokens.updated` |
| Listeners | `listener.created`, `listener.updated`, `listener.deleted` |
| Settings | `settings.updated`, `settings.relay.enabled_changed`, `settings.relay.rules_replaced`, `settings.tls_certificate.replaced`, `settings.tls_certificate.restored` |
| Messages | `message.deleted`, `message.deleted_all`, `message.folder_deleted`, `message.relayed`, `message.imported`, `message.exported`, `message.shared`, `message.share_revoked`, `message.retention_purged`, `message.storage_limit_exceeded` |
| Export | export jobs (user, time, format, scope, count, result) |
| Audit | `audit.retention_purged`, `audit.exported` |

Channels are Web, API (token), IMAP, POP3, SMTP, CLI and System. Secrets never reach the log (keys that look like secrets are rejected in code). Reading messages is not in this log: every read by any account goes to the separate **Read log** tab (Monitoring), see below. Database triggers block update and delete of entries except the retention purge; this protects against application errors, not against a person with access to the database file (no hash chain). If a write fails the operation continues and the failure is counted in Diagnostics.

### Read log

The **Read log** tab (Monitoring group) lists every read of a message by any account: a User, an administrator, an API token, IMAP, POP3, exports and the preview in the UI. It is separate from the Audit tab because reads are far more frequent. Each entry shows who read what (mailbox, folder, sender, subject; never the content), when, through which channel and from which IP. `kind` is `view`, `list`, `fetch` (IMAP/POP3) or `export`. A read by an **administrator** of a message outside their own scope (the access rules, groups and explicit accesses of their own account) is marked "admin, outside own scope". To keep the log small, opening one message produces one entry per account per 10 minutes, a message list one aggregated entry per folder per 10 minutes, one IMAP `FETCH` of many messages one aggregated entry, and every export its own entry. Filters: date range, reader, kind, channel, scope, mailbox, folder, subject or sender, message ID, IP; **CSV** exports the filtered list. Entries older than the audit retention (`AuditRetentionDays`, default 365 days) are deleted by the retention pass.

## Diagnostics

The **Diagnostics** tab shows a report without secrets: version, uptime, runtime and memory, running servers, database location and size, number of messages, mailboxes, users and sessions, the last migration, relay state, retention state and last run, audit statistics (events, failed sign-ins in 24 hours, write failures), a table of listeners with state and last error, and **warnings** (relay on, anonymous IMAP/POP3, passwords without TLS, no audit retention, storage limit exceeded, plain-text passwords in the deprecated `Users` list). Buttons: **Refresh**, **Run retention now**, **Check database** (SQLite quick check).

## Log files

Settings, tab **Log files**: **Write logs to files** copies the server log, audit log, read log, finished SMTP sessions and CSP violations to files, one event per line, for Wazuh, Splunk, Elastic, Graylog or another log collector. The logs in the panel stay as they are. It is off by default and needs no restart.

- **Format**: JSON (Wazuh, Splunk, Loki, Sentinel), ECS (Elastic, OpenSearch), GELF (Graylog), CEF (ArcSight) or LEEF (QRadar).
- **Folder**: `logs` in the data directory. It can be changed only in the settings file (`FileLogDirectory`) or with `--filelogdirectory=`.
- A full file, and every file at the end of the day (UTC), moves to the folder `archive`. Archived files are deleted after the chosen number of days or when all files together need more than the chosen disk space.
- The files contain logins, IP addresses, e-mail addresses and subjects, but no passwords, tokens or message content.
- **Diagnostics** shows whether the files can be written and how many events were lost.

Wazuh: choose JSON, then add the files `fakesmtp-*.json` of this folder to the agent as `localfile` with the format `json`. Rules for Wazuh 4.x and settings for the other systems are in the documentation (`docs/log-files.md`, `deploy/wazuh`).

## Retention

Settings, tab **Retention** (and configuration):

| Setting | Default | Meaning |
| --- | --- | --- |
| `MessageRetentionDays` | 0 | delete messages older than N days (0 = keep forever, up to 3650) |
| `MessageRetentionMaxStorageMb` | 0 | storage limit in MB (0 = no limit) |
| `MessageRetentionOverflowAction` | `WarnOnly` | when exceeded: warn only, or `DeleteOldest` |
| `NumberOfMessagesToKeep` | 0 | count limit per mailbox (0 = no limit) |
| `AuditRetentionDays` | 365 | 0 = forever, otherwise 30 to 3650 |
| `RetentionCheckIntervalMinutes` | 60 | 1 to 1440; the first pass runs a minute after start |

Each pass that deletes something is audited with the count.

## Sessions and server log

**Sessions** lists every SMTP session (end date, client address, number of messages, abnormal termination flag). Select one to read its full protocol log. **Delete** removes the selected sessions, **Clear** removes all, **Refresh** reloads. The number of sessions kept is set in Settings ("# of Sessions to Keep"). The session log covers whole connections, so it can show other people's messages; only administrators can see it.

**Server Log** shows the application log with filters for level and source, a text search, a period (**days** box, default 1 = the last 24 hours, up to 31) or an explicit From-To range that overrides it, **Auto-scroll**, **Refresh** and **Clear**. The log is kept in memory only (up to 10,000 entries, at most 31 days), so after a restart it starts empty.

## Settings dialog

Click the gear button (Settings, top right). The sections are grouped in the left-hand navigation (General, Mail servers, Routing and relay, Security and identity). Tabs:

![Settings dialog with the grouped left-hand navigation](wiki/settings-sidebar.png)

| Tab | Content |
| --- | --- |
| General | host name, allow remote connections, bind address, maximum message size (MB, 0 = none), disable IPv6, require authentication (SMTP, IMAP, POP3), number of messages and sessions to keep, disable HTML sanitising (danger), disable HTML validation and compatibility checks |
| Retention | see Retention |
| User Settings | page size, auto-view new messages, dark mode (follow system, dark, light), invert preview colours in dark mode |
| SMTP Server | port (0 = auto), TLS mode (None, STARTTLS, implicit TLS), require secure connection, authentication types allowed with and without TLS, allow any credentials, OAuth2/XOAUTH2 authority, audience and issuer, a JavaScript expression to validate credentials |
| IMAP Server | port (empty = off) |
| POP3 Server | port, TLS mode, require secure connection |
| Message Relay | see Relay |
| Mailboxes | mailboxes and routing by header or source filters, deliver to the sending user's default mailbox (the default mailbox of each account is set in Access > Users) |
| Desktop | Windows desktop app only |

Settings supplied by environment variable or command line are locked (disabled) in the dialog. Saving is audited (`settings.updated`, secrets only as "changed"). See [Installation and configuration](#/wiki/install) for sources and priority.

## Branding

The **Branding** tab in Settings gives the instance its own name and logo (PNG, JPEG or SVG up to 512 KB). The name replaces "Huherko FakeSMTP" in the header, the sign-in page, the browser tab and the About window; "Restore default branding" undoes it. The smtp4dev attribution, licence and version always stay visible. Settings live in the data directory, so updates keep them. SVG logos are cleaned of scripts and external references, and the file type is checked by content. Only administrators in a browser session can change it (not API tokens), and changes are audited.

![Branding tab](wiki/branding.png)

The sign-in page with a custom name:

![Sign-in page with custom branding](wiki/branding-login.png)

## API tokens

The **API tokens** tab in Settings controls the tokens users create for scripts and shows all of them.

![API tokens tab in Settings](wiki/api-tokens-admin.png)

- **Token length** is the total number of characters of new tokens: 64 (the minimum and the default) to 128. **Maximum lifetime** is how long a token may live: 1 to 365 days (one year is the hard limit). **Default lifetime** is used when a user does not choose one and cannot exceed the maximum. Users see the limits in their own "API tokens" dialog. Changes affect new tokens only; existing tokens keep working until they expire or are revoked.
- The list shows every token of every account: owner, name, status, created, expires, last used and a hint with the **first three and last three characters** (for example `fak…x9Q`). The token value is never shown to anyone after creation, not even to administrators: only its SHA-256 hash is stored. The first three characters are always `fak`, so the hint reveals three characters of the secret part, which is negligible against at least 276 random bits. Tokens created before this feature have no hint and show only their prefix.
- **Revoke** ends one token at once; **Reset all of user** revokes every active token of that account (the user can create new ones; a user may hold up to 20 active tokens). Both are audited (`api_token.revoked` per token with `byAdministrator`, and `api_token.reset` with the count). **Revoke** ends a token at once (audited as `api_token.revoked` with `byAdministrator`). Saving the settings is audited as `settings.api_tokens.updated` (old and new values).
- API tokens work without a second factor, by design (they are for automation), and cannot open this tab: it is for administrators in a browser session.

## Security checklist

- Keep the panel on `127.0.0.1` or put HTTPS in front of it; plain `http://` sends passwords and the session cookie in clear text.
- Use IMAP/POP3 listeners with TLS and switch off the default ones that have none.
- Leave relay off unless you need it, and define rules narrowly.
- Treat API tokens of administrators like passwords; they can replace the TLS certificate.
- Back up `database.db` and the data directory (it contains the private key of an uploaded certificate).
- There is no multi-factor authentication; use Entra ID to get it from Microsoft.

## Typical problems

| Problem | Remedy |
| --- | --- |
| A user sees nothing | They have no rules, or the account is disabled; check Access rules and the preview |
| Rule saved but old data shown | Saving applies from the next request; reload the page; use Reload if another admin changed the rules |
| Listener does not start | Settings > Listeners shows the reason (port in use, address not on this machine); fix and save again |
| Clients cannot connect from the network | Firewall: run `update-firewall-rules.ps1`; listener bound to loopback; remote connections off |
| Relay answers 409 | Relay is off, no rule matches every recipient, or the rule has no target server and Settings has none |
| TLS certificate rejected | See the list of reasons above; export the PFX with its private key |
| Panel unreachable after enabling HTTPS | Edit `ServerOptions:WebHttpsRedirect` to false in the data directory `appsettings.json`, restart |
| Locked-out administrator | Use `--reset-admin-password` on the server |
