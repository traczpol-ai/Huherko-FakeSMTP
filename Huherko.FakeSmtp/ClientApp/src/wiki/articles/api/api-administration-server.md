---
title: API: server administration
summary: Endpoints for relay rules, listeners, certificate, settings, logs, audit, sessions and branding.
order: 70
admin: true
keywords: api, relay, listeners, certificate, audit, sessions, server log, settings, certyfikat, ustawienia, dziennik
related: api-overview, relay-rules, listeners, tls-certificate, audit-log
features: ADMIN.server_settings_input, IDEM.settings_put, OBS.server_log_api, OBS.version, CONTRACT.response_schemas
---
Access: **user** = every signed-in account, session or [token](wiki:api-authentication); **perm** = needs the named permission; **admin** = administrator, session or token; **session only** = only in the browser session of the panel, a token gets `403`.

## Relay, listeners and certificate

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/admin/relay-rules` | admin, session only | rules, version, relay state, the server from Settings |
| `PUT /api/admin/relay-rules` | admin, session only | replaces the whole list: `{ "expectedVersion", "rules": [ { "name", "isEnabled", "action": "Forward", "scope": "Both", "redirectTo": [], "targetHost", "targetPort", "targetTlsMode", "conditions": [ { "type", "value" } ], "expression" } ] }`; list order is checking order; 400 messages name the field (`rules[0].conditions[1].value`); 409 stale version |
| `POST /api/admin/relay-rules/test` | admin, session only | `{ "messageId" or "sender", "recipients", "clientIp", "clientName", "receivedHeaders", "mode", "rules" }`; per-recipient decision, nothing is sent |
| `GET /api/admin/relay-rules/types` | admin, session only | condition types, actions, scopes, TLS modes |
| `GET /api/admin/listeners` | admin | listeners with `status`, `lastError`, `version` |
| `GET /api/admin/listeners/{id}` | admin | listeners with `status`, `lastError`, `version` |
| `POST /api/admin/listeners/validate?id=` | admin | check and trial bind, no change |
| `POST /api/admin/listeners` | admin | `{ "name", "protocol": "SMTP"/"IMAP"/"POP3", "bindAddress", "port", "enabled", "tlsMode": "None"/"StartTls"/"ImplicitTls" }`; without `tlsMode` IMAP and POP3 get `StartTls` |
| `PUT /api/admin/listeners/{id}` | admin | same plus `expectedVersion`; 409 on a stale version or a failed start (the previous configuration keeps running) |
| `DELETE /api/admin/listeners/{id}?expectedVersion=` | admin | delete |
| `GET /api/admin/tls-certificate` | admin | state, source, certificate data, warnings, `canUpload`, `canRestore` |
| `POST /api/admin/tls-certificate/validate` | admin | multipart `file`, `password`; checks only (400 with `errors`, 413 too large) |
| `POST /api/admin/tls-certificate` | admin | multipart `file`, `password`; saves and applies (200, 400, 409, 413, 500) |
| `DELETE /api/admin/tls-certificate` | admin | removes the uploaded certificate |
| `PUT /api/admin/tls-certificate/web` | admin | `{ "enabled", "redirect", "httpsUrl" }` (all optional): HTTPS of the panel and the redirect |

Certificate renewal from a script (administrator token; PowerShell 7):

```
Invoke-RestMethod https://mail-test.example/api/admin/tls-certificate -Method Post -Headers @{ Authorization = "Bearer $token" } -Form @{ file = Get-Item C:\Certificates\new.pfx; password = $pfxPassword }
```

An administrator token can replace the server certificate, so protect it like a password.

## Audit, diagnostics, sessions, log and settings

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/admin/audit` | admin | query: `from`, `to`, `category`, `action`, `outcome`, `actor`, `target`, `targetType`, `sourceIp`, `channel`, `page`, `pageSize` (default 50, maximum 200) |
| `GET /api/admin/audit/{id}` | admin | one event with details |
| `GET /api/admin/audit/filters` | admin | values for the filter lists |
| `GET /api/admin/message-reads` | admin | message read log: query `from`, `to`, `actor`, `kind`, `channel`, `sourceIp`, `adminOnly`, `mailbox`, `folder`, `messageId`, `text`, `page`, `pageSize` |
| `GET /api/admin/message-reads/filters` | admin | kinds and channels for the filter lists |
| `GET /api/admin/message-reads/export` | admin | the filtered read log as CSV, up to 50,000 rows (audited) |
| `GET /api/admin/audit/export` | admin | the filtered list as CSV, up to 50,000 rows (audited) |
| `GET /api/admin/diagnostics` | admin | the diagnostics report |
| `POST /api/admin/diagnostics/integrity-check` | admin | database quick check |
| `POST /api/admin/diagnostics/retention/run` | admin | run retention now |
| `GET /api/sessions?page=1&pageSize=5&days=1` | admin | SMTP sessions; `from` and `to` replace `days` |
| `GET /api/sessions/{id}` | admin | one session and its protocol log |
| `GET /api/sessions/{id}/log` | admin | one session and its protocol log |
| `DELETE /api/sessions/{id}` | admin | delete one or all sessions |
| `DELETE /api/sessions/*` | admin | delete one or all sessions |
| `GET /api/serverlog` | admin | the log as text, or with `/entries` as a list |
| `GET /api/serverlog/entries?level=&source=&search=&days=1` | admin | the log as text, or with `/entries` as a list |
| `GET /api/serverlog/sources` | admin | sources for the filter |
| `GET /api/serverlog/levels` | admin | levels for the filter |
| `DELETE /api/serverlog` | admin | clear the log |
| `GET /api/server` | signed in | server status and settings (secrets masked) |
| `POST /api/server` | admin | save settings (the Settings dialog); locked settings are refused |
| `GET /api/mailboxes` | signed in | mailboxes in your scope |
| `GET /api/clientsettings` | signed in | defaults for the web client (page size, dark mode and so on) |
| `GET /api/version` | signed in | version information |

## Branding, reports and health

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/branding` | anonymous | name and logo of this instance |
| `GET /api/branding/logo` | anonymous | the logo file |
| `GET /api/admin/branding` | admin, session only | settings of the branding |
| `PUT /api/admin/branding/name` | admin, session only | `{ "instanceName": "Test mail" }` |
| `POST /api/admin/branding/logo` | admin, session only | multipart `file`: PNG, JPEG or SVG up to 512 KB |
| `DELETE /api/admin/branding/logo` | admin, session only | removes the logo |
| `DELETE /api/admin/branding` | admin, session only | restores name and logo of the product |
| `GET /api/admin/csp-reports` | admin | collected [CSP reports](wiki:panel-protection) as a text file |
| `DELETE /api/admin/csp-reports` | admin | deletes them |
| `GET /api/health` | anonymous | [health check](wiki:health-check) |
