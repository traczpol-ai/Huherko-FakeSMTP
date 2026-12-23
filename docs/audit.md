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
| Messages | `message.deleted` (Web, IMAP, POP3), `message.deleted_all`, `message.folder_deleted`, `message.relayed`, `message.imported`, `message.exported`, `message.shared`, `message.share_revoked`, `message.retention_purged`, `message.storage_limit_exceeded` |
| Audit | `audit.retention_purged`, `audit.exported`, `audit.read_log_purged`, `audit.read_log_exported` |

**No secrets:** details with keys that look like a secret (`pass`, `secret`, `token`, `hash`, `key`, `cookie`...)
are rejected in the code itself; passwords never reach the audit log.

**Append-only:** SQLite triggers block every `UPDATE` and every `DELETE` except audit retention (which itself leaves
an entry). This protects against mistakes and against application code, **not** against someone with access to the database file; there is no hash chain.
An audit write failure does not abort the operation; it is counted and visible in Diagnostics.

## Message read log (ADR-088)

Reading messages is **not** in the audit log above. Every read of a message by any account goes to a separate log, because there are many times more reads than administrative events: the table `MessageReadEvents`, the **Read log** tab (Monitoring group, Administrator only), `GET api/admin/message-reads` (+ `/filters`, `/export`). Audited reads: a User, an administrator (inside and outside their own scope), an API token, an IMAP or POP3 client, a message export and the preview in the UI (details, HTML, plain text, source, parts, attachments, `.eml` download).

Each entry has: UTC time, reader (ID and login), channel (`Web`/`API`/`IMAP`/`POP3`), source IP, `kind`, `adminOnly`, number of messages, and metadata only (message ID, mailbox, folder, received date, envelope sender, subject; for several messages the mailboxes and up to 50 ids in the details), never the content. Out-of-scope or missing messages (404) are not reads.

`kind`:

- `view`: opening a message in the UI or API. One entry per account and message per 10 minutes, because one preview is several requests.
- `list`: a message list or the new-messages poll. One aggregated entry (count, mailboxes, up to 50 ids) per account and folder per 10 minutes. An empty list leaves no entry.
- `fetch`: IMAP `FETCH` and POP3 `RETR`/`TOP`. One entry per account and message per 10 minutes; one `FETCH` of many messages is one aggregated entry. Anonymous IMAP/POP3 (when enabled) is recorded without a reader.
- `export`: `.eml`/`.msg` download or an export job. Always one entry per export (never throttled); an export run in another user's scope carries `scopeUserId`.

`adminOnly` is true when an administrator read a message outside their own scope (the access rules, user groups and explicit accesses of the administrator's own account, evaluated as for a User), i.e. a message visible only because of the role (ADR-082). A read inside the administrator's own scope has `adminOnly` false. Exactly one entry kind per read: never both.

Filters: date range, reader (part of the login), kind, channel, scope (administrator outside own scope / own scope), mailbox, folder, subject or sender text, message ID, IP; CSV export of up to 50,000 rows with the same filters (the export itself is recorded in the audit log as `audit.read_log_exported`). There is no write or delete API.

**Retention and size.** The read log follows `AuditRetentionDays` (default 365, 0 = no limit); the retention pass deletes older entries and leaves `audit.read_log_purged` in the audit log. The throttling above keeps it to roughly one small row per account, message and 10 minutes. The throttling window is in memory and resets on restart. A failed write is counted in Diagnostics (audit write failures) and never breaks the read. Unlike the audit log, the read log has no database triggers against UPDATE/DELETE (no hash chain either).

Older installations may have `message.admin_read` entries in the audit log (ADR-082); they stay readable there and are no longer written.

## Copy in files

The audit log, the read log and the other logs can also be written to files for Wazuh or another log collector: see [Log files](log-files.md).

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
