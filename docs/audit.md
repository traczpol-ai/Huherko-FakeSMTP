# Audit, retention and diagnostics

## Audit log

The `AuditEvents` table in the database. Read access for the Administrator only: the **Audit** tab and `GET api/admin/audit`
(filters: dates, category, action, result, actor, target, IP, text; entry details; CSV export of up to 50,000 rows).
There is no write or delete API.

Every entry: UTC time, category, action, result (`Success`/`Failure`/`Denied`), actor (ID and login), channel
(`Web`/`API` (token, ADR-042)/`IMAP`/`POP3`/`SMTP`/`CLI`/`System`), source IP, target (type, ID, name), JSON details.

| Area | Actions |
|---|---|
| Sign-in | `auth.login.succeeded`, `auth.login.failed`, `auth.login.locked`, `auth.lockout`, `auth.logout`, `auth.password.changed`, `auth.password.change_failed`, `auth.bootstrap.admin_created` |
| Users | `user.created`, `user.updated`, `user.password_reset`, `user.unlocked`, `user.deleted` (denials too) |
| ACL | `acl.rules.replaced` (added/removed `TYPE=value`) |
| Passkeys (ADR-076) | `passkey.registered`, `passkey.registration_failed`, `passkey.removed`, `passkey.reset`, `passkey.login.succeeded`, `passkey.login.failed` (reason), `settings.passkeys.updated` (global requirement) |
| API tokens | `api_token.created`, `api_token.revoked`, `api_token.denied` (reason; known token only, at most once an hour), `api_token.reset`, `settings.api_tokens.updated` (length and lifetime limits) |
| Listeners | `listener.created`, `listener.updated`, `listener.deleted` (failed starts too) |
| Settings | `settings.updated` (values only from an allow-list, secrets as "changed"), `settings.relay.enabled_changed`, `settings.tls_certificate.replaced` / `.restored` (subject, thumbprint, validity; no PFX password) |
| Messages | `message.deleted` (Web, IMAP, POP3), `message.deleted_all`, `message.folder_deleted`, `message.relayed`, `message.imported`, `message.exported`, `message.read`, `message.admin_read`, `message.retention_purged`, `message.storage_limit_exceeded` |
| Audit | `audit.retention_purged`, `audit.exported` |

**No secrets:** details with keys that look like a secret (`pass`, `secret`, `token`, `hash`, `key`, `cookie`...)
are rejected in the code itself; passwords never reach the audit log.

**Append-only:** SQLite triggers block every `UPDATE` and every `DELETE` except audit retention (which itself leaves
an entry). This protects against mistakes and against application code, **not** against someone with access to the database file; there is no hash chain.
An audit write failure does not abort the operation; it is counted and visible in Diagnostics.

### Message reads (`message.read`, ADR-088)

Every read of a message by any account is audited: a User, an administrator inside their own scope, an API token, an IMAP or POP3 client, a message export and the preview in the UI. Filter the **Audit** tab by the event `message.read` (category `message`), by actor, by channel or by target. The entry carries metadata only (mailbox, folder, received date, envelope sender, subject) and never the content. `kind`:

- `view`: opening a message in the UI or API (details, HTML, plain text, source, parts, attachments, `.eml` download). One entry per account and message per 10 minutes, because one preview is several requests.
- `list`: a message list or the new-messages poll. One aggregated entry (count, mailboxes, up to 50 ids) per account and folder per 10 minutes. An empty list leaves no entry.
- `fetch`: IMAP `FETCH` and POP3 `RETR`/`TOP`. One entry per account and message per 10 minutes; one `FETCH` of many messages is one aggregated entry. Channel `IMAP` or `POP3` and the client address are recorded. Anonymous IMAP/POP3 (when enabled) is audited without an actor.
- `export`: `.eml`/`.msg` download or an export job. Always one entry per export (never throttled); an export run in another user's scope carries `scopeUserId`.

A message that is not in the caller's scope returns 404 and is not audited as a read. Reads cost one small row per window, so the log stays small; the existing audit retention (`AuditRetentionDays`, default 365) applies. Read-state changes (marking read) are not reads.

### Administrator reads of other people's messages (`message.admin_read`)

An administrator sees every message because of the role. Every read of a message that is **outside the administrator's own scope** (the access rules, user groups and explicit accesses of the administrator's own account, evaluated as for a User) is audited:

- `kind` = `view`: opening a message (details, HTML, plain text, source, parts, attachments). One entry per administrator and message per 10 minutes, because one preview is several requests.
- `kind` = `list`: a message list or the new-messages poll. One aggregated entry (count, mailboxes) per administrator and folder per 10 minutes, not one per row.
- `kind` = `export`: `.eml`/`.msg` download or an export job in the administrator's own scope. Always one entry per export.

The entry carries metadata only (mailbox, folder, received date, envelope sender, subject; for several messages the count, mailboxes and up to 50 ids) and never the content. Reads of the administrator's own messages (inside their own scope) are recorded as `message.read`, not as `message.admin_read`; one read never produces both for the same message. The channel is Web or API, so a read through an API token shows up under the token's channel. Exporting in another user's scope (`scopeUserId`) is audited by the export events. IMAP and POP3 sessions of an administrator are audited the same way (kind `fetch`).

## Retention

The **Retention** tab in Settings (Administrator), values stored in the settings:

| Setting | Default | Meaning |
|---|---|---|
| `MessageRetentionDays` | 0 | delete messages older than N days (0 = no limit, up to 3650) |
| `MessageRetentionMaxStorageMb` | 0 | message size limit in MB (0 = no limit) |
| `MessageRetentionOverflowAction` | `WarnOnly` | when exceeded: only a warning, or `DeleteOldest` |
| `NumberOfMessagesToKeep` | 0 | count limit (upstream: 100, silently deleted) |
| `AuditRetentionDays` | 365 | 0 = no limit, or 30-3650 |
| `RetentionCheckIntervalMinutes` | 60 | 1-1440; the first pass a minute after start |

Every pass that deleted something or detected an overflow is in the audit log (with the number of messages). Manual
run: Diagnostics → "Run retention now" (`POST api/admin/diagnostics/retention/run`).

## Diagnostics

The **Diagnostics** tab (`GET api/admin/diagnostics`, Administrator only): version, database (size, pending
migrations), message and user counts, locked accounts, retention state, audit (count, oldest entry,
write failures), listener state, relay and warnings (relay on, anonymous IMAP/POP3, no audit retention,
storage limit exceeded). `POST integrity-check` runs `PRAGMA quick_check`. The report contains no secrets.
