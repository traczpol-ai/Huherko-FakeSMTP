---
title: Audit log
summary: Who signed in, changed settings or deleted messages; with all event names.
order: 30
admin: true
keywords: audit, events, history, compliance, audyt, zdarzenia, historia zmian, kto zmienił
related: read-log, log-files, retention, security-model
features: OBS.audit_trail, UI.audit_diagnostics_screens
where: Monitoring, Audit
access: Administrator
requires: nothing
status: verified
---
## Step by step

1. Open **Monitoring**, **Audit**.
2. Choose a period and filters.
3. Click a row to see the details, for example old and new values and the IP address.
4. Press **CSV** to save the filtered list.

## Options and defaults

| Filter | Meaning |
| --- | --- |
| days, From, To | by default the last day; up to 365 days or any period |
| Category, Event | area or exact name |
| Outcome | Success, Failure, Denied |
| Actor, Target | who did it, and to what |
| IP | address of the client |

| Limit | Value |
| --- | --- |
| Entries are kept | 365 days, see [Retention](wiki:retention) |
| Lines in a CSV file | 50,000 |

Channels: Web, API, IMAP, POP3, SMTP, CLI, System.

## Events

| Area | Events |
| --- | --- |
| Sign-in | `auth.login.succeeded`, `auth.login.failed`, `auth.login.locked`, `auth.lockout`, `auth.logout`, `auth.password.changed`, `auth.password.change_failed`, `auth.bootstrap.admin_created` |
| Passkeys | `passkey.registered`, `passkey.registration_failed`, `passkey.removed`, `passkey.reset`, `passkey.login.succeeded`, `passkey.login.failed`, `settings.passkeys.updated` |
| Entra ID | `auth.entra.login_denied`, `auth.entra.link_set`, `auth.entra.link_removed`, `auth.entra.settings_updated`, `auth.entra.tenant_created`, `auth.entra.tenant_updated`, `auth.entra.tenant_deleted`, `auth.entra.app_registered` |
| Users | `user.created`, `user.updated`, `user.password_reset`, `user.unlocked`, `user.deleted`, `user.admin_recovered`, `user.legacy_imported` |
| Groups and rules | `user_group.created`, `user_group.updated`, `user_group.members_replaced`, `user_group.deleted`, `acl.rules.replaced`, `acl_object.created`, `acl_object.updated`, `acl_object.deleted` |
| API tokens | `api_token.created`, `api_token.revoked`, `api_token.reset`, `api_token.denied`, `settings.api_tokens.updated` |
| Messages | `message.trashed`, `message.deleted`, `message.deleted_all`, `message.folder_deleted`, `message.relayed`, `message.imported`, `message.exported`, `message.shared`, `message.share_revoked`, `message.retention_purged`, `message.storage_limit_exceeded` |
| Mail rules | `mail_rule.created`, `mail_rule.updated`, `mail_rule.deleted`, `mail_rule.run` |
| Exports | `export.created`, `export.completed`, `export.failed`, `export.cancelled`, `export.downloaded`, `export.deleted`, `export.denied`, `export.permissions_changed`, `export.template_saved`, `export.template_deleted` |
| Listeners | `listener.created`, `listener.updated`, `listener.deleted` |
| Settings | `settings.updated`, `settings.relay.enabled_changed`, `settings.relay.rules_replaced`, `settings.tls_certificate.replaced`, `settings.tls_certificate.restored`, `settings.web_https.changed`, `settings.branding.name_changed`, `settings.branding.logo_set`, `settings.branding.logo_removed`, `settings.branding.reset` |
| Log itself | `audit.exported`, `audit.read_log_exported`, `audit.retention_purged`, `audit.read_log_purged` |
| Log files | `file_log.enabled`, `file_log.disabled`, `file_log.events_dropped` (only in the [log files](wiki:log-files)) |

`message.admin_read` appears only in old entries. Reading is now in the [read log](wiki:read-log).

## Example

"Who deleted this message?": Category Messages, event `message.deleted`, target = id or subject of the message. The row shows the account, time, channel and address.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| An event is missing | extend the period; the default is one day |
| "Write failures" in [Diagnostics](wiki:diagnostics-screen) is not 0 | the disk was full or the database was locked; the server log has the reason |

## Limitations

A person with write access to the database file could change entries; the log has no signature. If you need that safety, send the [log files](wiki:log-files) to another system.

## Security

Nobody can change or delete entries in the panel or the API. Only the retention deletes old ones, and it records that. Values that look like a secret are never stored.
