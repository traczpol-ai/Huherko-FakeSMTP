# REST API reference

All paths are relative to the server address (for example `http://127.0.0.1:5000`). Authentication, headers, status codes and error bodies are explained in the [API guide](#/wiki/api); the OpenAPI document `/api/v1/swagger.json` is the authoritative machine-readable list of the running server.

Access column: **user** = any signed-in user (session or token), **perm** = needs the named permission, **admin** = Administrator role (session or token), **admin, session only** = Administrator in a browser session; a token is refused. Examples assume `TOKEN` holds an API token: `-H "Authorization: Bearer $TOKEN"`.

## Account and sign-in

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/account/me` | anonymous | session state; also sets the `XSRF-TOKEN` cookie. Returns `isAuthenticated`, `userName`, `role`, `isAdministrator`, `mustChangePassword`, `canMarkMessagesRead`, `canDeleteMessages`, `setupRequired` |
| `POST /api/account/login` | anonymous | body `{ "userName", "password" }`; 200 with the same data as `me`, 401 with a generic error (wrong login, wrong password, locked), 401 when password sign-in is disabled for users |
| `POST /api/account/logout` | anonymous | ends the server-side session |
| `POST /api/account/change-password` | signed in, session only | body `{ "currentPassword", "newPassword", "confirmPassword" }`; also allowed while a password change is forced |
| `GET /api/account/entra/status` | anonymous | `{ "enabled", "localLoginEnabled", "tenants": [ { "id", "name" } ] }`: the enabled tenants (one sign-in button each) and the sign-in policy |
| `GET /api/account/entra/login?tenant={id}` | anonymous | starts the Entra sign-in for the tenant `id` from `status` (redirects to Microsoft); without `tenant` only while exactly one tenant is enabled |
| `GET /api/account/entra/callback` | anonymous | the redirect target registered in Azure (`code`, `state`, `error` query parameters); not called by hand |
| `GET /setup`, `POST /setup` | anonymous, only while no administrator exists | the bootstrap page (form fields login, password, confirmation, token) |

## API tokens

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/account/tokens` | user, session only | your tokens: `id`, `name`, `display` (masked), `hint`, `createdAt`, `expiresAt`, last use, status |
| `POST /api/account/tokens` | user, session only | body `{ "name": "CI", "expiresInDays": 90 }` (name up to 128 characters, days 1 to 365). Returns `{ "token": {...}, "value": "fakesmtp_..." }`; **the value is shown only here** |
| `DELETE /api/account/tokens/{tokenId}` | user, session only | revoke |
| `GET /api/admin/users/{userId}/tokens` | admin, session only | tokens of a user |
| `DELETE /api/admin/users/{userId}/tokens/{tokenId}` | admin, session only | revoke a user's token |
| `GET /api/account/tokens/settings` | user, session only | limits for the create form: `tokenLength`, `defaultExpiryDays`, `maxExpiryDays` |
| `GET /api/admin/api-tokens` | admin, session only | tokens of all accounts: owner (`userId`, `userName`), name, `hint` (first 3 and last 3 characters, never the value), dates, status |
| `DELETE /api/admin/users/{userId}/tokens` | admin, session only | reset: revoke all active tokens of the account, returns `{ "revoked": n }` |
| `GET`, `PUT /api/admin/api-tokens/settings` | admin, session only | body `{ "tokenLength": 64, "defaultExpiryDays": 90, "maxExpiryDays": 365 }`; length 64 to 128, lifetime at most 365 days; affects new tokens only |

Limits: 20 active tokens per account; a token cannot be created with a token.

## Messages

Scope: only messages the caller may see; anything else is 404.

### Listing and reading

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/messages` | user | paged list (parameters below) |
| `GET /api/messages/new` | user | messages newer than `lastSeenMessageId`; parameters `lastSeenMessageId`, `mailboxName`, `pageSize` (default 50) |
| `GET /api/messages/counts` | user | message and unread counts per mailbox and folder |
| `GET /api/messages/folders` | user | folder paths available to the caller (for a user: their own folders) |
| `GET /api/messages/{id}` | user | full message: headers, parts, warnings, relay state |
| `GET /api/messages/{id}/attachments` | user | `partId`, `fileName`, `contentType`, `contentId`, `isInline`, `size`, `url` |
| `GET /api/messages/{id}/part/{partId}/content` | user | content of a part; `?download=true` makes it an attachment download |
| `GET /api/messages/{id}/part/{partId}/source` and `/raw` | user | decoded and encoded source of a part |
| `GET /api/messages/{id}/html` | user | sanitised HTML body; `?sanitize=false` is allowed for administrators only (403 otherwise) |
| `GET /api/messages/{id}/plaintext` | user | plain text body |
| `GET /api/messages/{id}/source` and `/raw` | user | decoded and encoded message source |
| `GET /api/messages/{id}/download` | user | the message as `.eml` |
| `GET /api/messages/{id}/msg` | user | the message as Outlook `.msg` |

**List parameters** (`GET /api/messages`):

| Parameter | Meaning |
| --- | --- |
| `searchTerms` | text searched in subject, sender, recipients, body and attachment names |
| `mailboxName` | mailbox, default `Default` |
| `folderName` | folder path such as `INBOX`, `Sent Items` or `Projects/Alpha` |
| `sortColumn` | `receivedDate` (default), `from`, `to`, `subject`, `attachmentCount`, `isUnread`, `isRelayed`, `deliveredTo` |
| `sortIsDescending` | default `true` |
| `page`, `pageSize` | page from 1; page size 1 to 1000 (default 5) |
| `from`, `to`, `subject`, `messageId`, `cc` | field filters (contains; `messageId` exact) |
| `receivedFrom`, `receivedTo` | date range (ISO 8601) |
| `sourceIp` | an IP address or CIDR subnet |
| `listener` | `port` or `address:port` |
| `hasAttachments` | `true` or `false` |
| `unread` | `true` or `false`, evaluated against **your** read state |
| `mailFrom`, `rcptTo` | envelope sender and recipient |

All given filters combine with AND. Invalid values answer 400 with a list of the faulty fields.

```
curl -H "Authorization: Bearer $TOKEN" "http://127.0.0.1:5000/api/messages?folderName=INBOX&unread=true&sortColumn=receivedDate&pageSize=20"
```

Response (shortened):

```
{
  "results": [
    { "id": "7d0c...", "from": "robot@build.test", "to": ["alice@example.com"], "deliveredTo": "alice@example.com",
      "receivedDate": "2026-12-12T08:15:00Z", "subject": "Build 42 finished", "attachmentCount": 1,
      "isUnread": true, "isRelayed": false, "hasWarnings": false }
  ],
  "currentPage": 1, "pageCount": 1, "pageSize": 20, "rowCount": 1
}
```

### Read state, folders and deleting

| Request | Access | Purpose |
| --- | --- | --- |
| `POST /api/messages/{id}/markRead` | perm: can mark messages as read | mark one message read for you |
| `POST /api/messages/bulk/markRead` | perm: can mark messages as read | body `{ "ids": [...], "read": true }`; returns `updated` and `notFound` |
| `POST /api/messages/markAllRead?mailboxName=Default` | perm: can mark messages as read | everything in scope |
| `POST /api/messages/bulk/move` | user | body `{ "ids": [...], "folderId": "<folder guid>" }`; returns `updated` and `removed` |
| `POST /api/messages/bulk/copy` | user | same body; adds a placement in the folder |
| `POST /api/messages/bulk/trash` | user | `{ "ids": [...] }`: to Deleted Items, or out of your view when already there |
| `POST /api/messages/bulk/delete` | perm: can delete messages | `{ "ids": [...] }` up to 500: **permanent**, for all users; returns `deleted` and `notFound`; audited per message |
| `DELETE /api/messages/{id}` | perm: can delete messages | permanent delete of one message |
| `DELETE /api/messages/*?mailboxName=Default` | perm: can delete messages | permanent delete of everything in scope |

Bulk calls take at most 500 ids (folder operations up to 1000); more, or an empty list, answers 400.

```
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{"ids":["7d0c..."],"read":true}' http://127.0.0.1:5000/api/messages/bulk/markRead
```

### Sending, relay and import (administrators)

| Request | Access | Purpose |
| --- | --- | --- |
| `POST /api/messages/send` | admin | sends a new message. Query: `to`, `cc`, `bcc`, `from`, `subject`, `deliverToAll`, and repeated `header=Name: value`. Body: HTML (`Content-Type: text/html`) or multipart with `bodyHtml` and `attachments`. 400 for reserved or invalid headers (From, To, Subject, Received, DKIM-Signature and similar), 409 when relay is off or blocked by rules |
| `POST /api/messages/{id}/reply` | admin | same parameters, replies to a message |
| `POST /api/messages/send/raw` | admin | body is a whole `.eml` (`Content-Type: message/rfc822`, up to 50 MB); optional `from` (envelope sender) and `to` (envelope recipients, comma-separated). Every sender (envelope, From, Sender) and every recipient must pass the relay rules. 200, 400, 403, 409 |
| `POST /api/messages/{id}/relay` | admin | body `{ "overrideRecipientAddresses": ["a@x"] }` (optional); 409 when relay is off or blocked |
| `POST /api/messages/bulk/relay` | admin | body `{ "ids": [...], "overrideRecipientAddresses": [...] }`; returns `results` with `id`, `status` (`relayed`, `blocked`, `failed`, `notFound`) and `detail` |
| `PUT /api/messages?mailboxName=Default&folderName=INBOX` | admin | body is a raw `.eml`; the mailbox and folder must exist (400 otherwise); audited as `message.imported` |

```
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: text/html" --data '<p>Body</p>' "http://127.0.0.1:5000/api/messages/send?from=qa@my-company.test&to=dev@customer.test&subject=Test&deliverToAll=false&header=X-Test-Run%3A%2042"
```

### Import and export of files

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/messages/import/targets` | user | users and groups who can be given access on import |
| `POST /api/messages/import` | user | multipart: `files` (one or more `.eml` or `.msg`, each up to 25 MB), `userIds`, `groupIds`, `folder` (one of your folder paths). Returns `results` per file, `imported` and `failed`; a bad file never stops the rest |
| `GET /api/messages/{id}/shares` | owner, admin | who has access to an imported message (others get `404`) |
| `POST /api/messages/{id}/shares` | owner, admin | `{ "userIds": [...], "groupIds": [...] }` gives access; repeating a grant is ignored; unknown or disabled users and groups give `400` |
| `DELETE /api/messages/{id}/shares/{grantId}` | owner, admin | revokes one grant at once (web, API, IMAP, POP3, exports); the owner's own access cannot be revoked |
| `POST /api/messages/export` | user | quick EML or MSG export: `{ "ids": [...up to 200], "format": "eml" }`; one message returns a file, several a ZIP |

```
curl -X POST -H "Authorization: Bearer $TOKEN" -F "files=@mail1.eml" -F "files=@mail2.msg" -F "folder=Archive" http://127.0.0.1:5000/api/messages/import
```

## Folders and mail rules (your own)

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/mail/folders` | user | your folders: `id`, `parentId`, `name`, `path`, `kind` (`Inbox`, `Drafts`, `Sent`, `Deleted`, `Junk`, `Archive`, `Custom`), `depth`, `isSystem` |
| `POST /api/mail/folders` | user | `{ "name": "Alpha", "parentId": "<guid or null>" }` |
| `PUT /api/mail/folders/{id}` | user | rename and/or move: `{ "name", "parentId", "moveToRoot": true }`; system folders are refused |
| `DELETE /api/mail/folders/{id}` | user | deletes a custom folder; messages go to Deleted Items |
| `GET /api/mail/rules` | user | your rules in priority order |
| `POST /api/mail/rules` | user | create (body below) |
| `PUT /api/mail/rules/{id}` | user | replace |
| `DELETE /api/mail/rules/{id}` | user | delete |
| `POST /api/mail/rules/test` | user | dry run of a rule body on your latest messages: `scanned`, `matched`, `samples` |
| `POST /api/mail/rules/{id}/run` | user | apply a saved rule to your latest messages: `scanned`, `matched` |
| `GET /api/mail/rules/from-message/{messageId}` | user | suggested values for a rule from a message |

Folder limits: name up to 255 characters, nesting 8 levels, 500 folders per user; duplicates answer 409.

Rule body:

```
{
  "name": "Build robots",
  "priority": 0,
  "isEnabled": true,
  "stopProcessing": true,
  "matchAll": true,
  "conditions": [ { "field": "SenderDomain", "operator": "Equals", "value": "build.test" } ],
  "actions": [ { "type": "MoveToFolder", "folder": "Projects/Alpha" }, { "type": "MarkRead" } ]
}
```

Fields: `Sender`, `SenderDomain`, `Recipient`, `Subject`, `Body`. Operators: `Contains`, `Equals`, `StartsWith`, `EndsWith`. Actions: `MoveToFolder`, `CopyToFolder` (with `folder` path), `MarkRead`, `MarkImportant`, `SetCategory` (with `category`), `DeleteFromMyMailbox`. Limits: 100 rules per user, 10 conditions and 10 actions per rule, values up to 500 characters.

## Exports

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/exports/options` | user | `permissions`, allowed `formats` (lower case) and the column dictionary (`key`, `label`, `isDefault`) |
| `POST /api/exports` | user, needs the matching EXPORT_* permission | create a job; 202 with the job and `Location` header; 403 without permission |
| `GET /api/exports` | user | your last 50 jobs |
| `GET /api/exports/{id}` | user | status |
| `GET /api/exports/{id}/download` | user | the file; another user's job is 404 |
| `DELETE /api/exports/{id}` | user | cancels a running job or deletes a finished one with its file |
| `GET /api/exports/templates` | user | your templates and global ones |
| `POST /api/exports/templates` | user | create; `isGlobal` only for administrators |
| `PUT /api/exports/templates/{id}` and `DELETE /api/exports/templates/{id}` | user | change or delete |

Request body of `POST /api/exports`:

| Field | Meaning |
| --- | --- |
| `format` | `eml`, `msg`, `csv`, `xlsx`, `pdf`, `pst` |
| `mode` | `selected` (needs `messageIds`), `folders` (needs `folders`, optional `includeSubfolders`), `search` (`searchTerms` and/or `search` filter object as in the list), `all` |
| `dateFrom`, `dateTo` | restrict by received date |
| `targetUserId` | export another user's mailbox (needs EXPORT_OTHER_USERS) |
| `columns` | column keys for CSV and XLSX; default columns when empty |
| `options` | string map. CSV: `delimiter` (`comma`, `semicolon`), `bom`, `header`. XLSX: `header`, `sheetPerFolder`. PDF: `pdfMode` (`combined`, `zip`), `orientation` (`portrait`, `landscape`), `headers`, `messageId`, `folder`, `exportDate`, `pageNumbers`, `titlePage`, `toc`, `attachments` (`list`, `embed`, `none`). PST: `pstMaxSizeMb` (50 to 40000) |

Job view: `id`, `format`, `status` (`Queued`, `Running`, `Completed`, `Failed`, `Cancelled`, `Expired`), `totalCount`, `processedCount`, `errorCount`, `progressPercent`, `messages`, `fileName`, `fileSize`, `canDownload`, `createdAt`, `finishedAt`, `expiresAt`.

```
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{"format":"csv","mode":"folders","folders":["INBOX"],"includeSubfolders":true,"columns":["subject","from","receivedDate"],"options":{"delimiter":"semicolon","bom":"true"}}' http://127.0.0.1:5000/api/exports
curl -H "Authorization: Bearer $TOKEN" http://127.0.0.1:5000/api/exports/<id>
curl -H "Authorization: Bearer $TOKEN" -o export.csv http://127.0.0.1:5000/api/exports/<id>/download
```

Column keys: `id`, `messageId`, `from`, `fromEmail`, `to`, `toEmails`, `cc`, `bcc`, `subject`, `sentDate`, `receivedDate`, `size`, `folder`, `isRead`, `isFlagged`, `categories`, `attachmentCount`, `attachmentNames`, `attachmentSizes`, `attachmentTypes`, `senderIp`, `senderDomain`, `recipientDomains`, `relayed`, `relayTo`, `relayDate`, `relayError`, `bodyText`, `bodyHtml`. Limits (configuration): 100000 messages per job, 2 concurrent jobs, files kept 24 hours.

## Administration: users, groups, rules

All of these are **admin, session only**.

| Request | Purpose |
| --- | --- |
| `GET /api/admin/users`, `GET /api/admin/users/{id}` | accounts |
| `POST /api/admin/users` | body `{ "userName", "displayName", "role": "User" or "Administrator", "authMethod": "Local" or "Entra", "password", "confirmPassword", "entraUpn", "entraTenantId", "canMarkMessagesRead", "canDeleteMessages", "canViewAllRecipients", "defaultMailbox" }`; for `Entra` no password is given, `entraUpn` defaults to the login and `entraTenantId` (a configured Tenant ID) may be left out while one tenant exists; 201 |
| `PUT /api/admin/users/{id}` | partial update: `userName`, `displayName`, `role`, `isEnabled`, `mustChangePassword`, `defaultMailbox` (empty = Default) and the three permissions |
| `POST /api/admin/users/{id}/reset-password` | `{ "newPassword", "confirmPassword" }` (user must change it at next sign in) |
| `POST /api/admin/users/{id}/unlock` | clears a lock-out |
| `GET /api/admin/legacy-users`, `POST /api/admin/legacy-users/import` | entries of the old `ServerOptions.Users` list that are not accounts yet; import creates them as User accounts (passwords hashed, `defaultMailbox` kept) |
| `DELETE /api/admin/users/{id}` | deletes (not yourself, not the last administrator) |
| `GET /api/admin/user-groups`, `GET /api/admin/user-groups/{id}` | groups (numeric ids) |
| `POST /api/admin/user-groups`, `PUT /api/admin/user-groups/{id}` | body `{ "name", "description", "isEnabled", "canMarkMessagesRead", "canDeleteMessages", "canViewAllRecipients", "memberIds": [guid] }` |
| `DELETE /api/admin/user-groups/{id}` | delete a group |
| `GET /api/admin/user-groups/{id}/access-rules`, `PUT ...` | rules of a group (same body as for users) |
| `GET /api/admin/user-groups/{id}/access-rules/expression`, `PUT ...` | the same as text: `{ "expression", "expectedVersion" }` |
| `GET /api/admin/access-rule-types` | the list of rule type names |
| `GET /api/admin/users/{id}/access-rules` | rules, `version`, whether they apply |
| `PUT /api/admin/users/{id}/access-rules` | replace: `{ "expectedVersion", "rules": [ { "type", "value", "isEnabled" } ], "groups": [ { "operator": "AND" or "OR", "rules": [...], "groups": [...] } ] }`; 409 on a stale version |
| `GET /api/admin/users/{id}/access-rules/expression`, `PUT ...` | the same as text `{ "expression", "expectedVersion" }` |
| `GET /api/admin/users/{id}/access-rules/preview` | what the user sees now (count, unread, mailboxes, 10 newest) |
| `POST /api/admin/users/{id}/access-rules/preview` | the same for proposed rules in the body, without saving |
| `POST /api/admin/access-expressions/test` | `{ "expression", "samples": [ { "envelopeFrom", "headerFrom", "recipients", "clientAddress", "localAddress", "localPort" } ] }` returns `valid`, `errors` (with positions), `normalized`, `matches` per sample |
| `GET /api/admin/acl-objects`, `GET .../{id}` | object groups |
| `POST /api/admin/acl-objects`, `PUT .../{id}` | `{ "name", "description", "kind", "entries": [...] }` (kind: addresses, domains or IPs) |
| `DELETE /api/admin/acl-objects/{id}` | refused while rules use the group |
| `GET /api/admin/export-permissions` | users, groups and the list of all permissions |
| `PUT /api/admin/export-permissions/users/{id}`, `.../groups/{id}` | `{ "permissions": ["EXPORT_CSV", "EXPORT_PDF"] }` (EML, MSG, CSV, XLSX, PDF, PST, OTHER_USERS) |

Example, make a user see mail sent to them:

```
{ "expression": "RECIPIENT_EMAIL = \"alice@example.com\" OR SENDER_DOMAIN = partners.example", "expectedVersion": "<version from GET>" }
```

## Administration: relay, listeners, TLS, Entra

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/admin/relay-rules` | admin, session only | rules, version, relay state, the server from Settings |
| `PUT /api/admin/relay-rules` | admin, session only | replaces the whole list: `{ "expectedVersion", "rules": [ { "name", "isEnabled", "action": "Forward", "scope": "Both", "redirectTo": [], "targetHost", "targetPort", "targetTlsMode", "conditions": [ { "type", "value" } ], "expression" } ] }`; list order is checking order; 400 messages name the field (`rules[0].conditions[1].value`); 409 stale version |
| `POST /api/admin/relay-rules/test` | admin, session only | `{ "messageId" or "sender", "recipients", "clientIp", "clientName", "receivedHeaders", "mode", "rules" }`; per-recipient decision, nothing is sent |
| `GET /api/admin/relay-rules/types` | admin, session only | condition types, actions, scopes, TLS modes |
| `GET /api/admin/listeners`, `GET .../{id}` | admin | listeners with `status`, `lastError`, `version` |
| `POST /api/admin/listeners/validate?id=` | admin | check and trial bind, no change |
| `POST /api/admin/listeners` | admin | `{ "name", "protocol": "SMTP"/"IMAP"/"POP3", "bindAddress", "port", "enabled", "tlsMode": "None"/"StartTls"/"ImplicitTls" }` |
| `PUT /api/admin/listeners/{id}` | admin | same plus `expectedVersion`; 409 on a stale version or a failed start (the previous configuration keeps running) |
| `DELETE /api/admin/listeners/{id}?expectedVersion=` | admin | delete |
| `GET /api/admin/tls-certificate` | admin | state, source, certificate data, warnings, `canUpload`, `canRestore` |
| `POST /api/admin/tls-certificate/validate` | admin | multipart `file`, `password`; checks only (400 with `errors`, 413 too large) |
| `POST /api/admin/tls-certificate` | admin | multipart `file`, `password`; saves and applies (200, 400, 409, 413, 500) |
| `DELETE /api/admin/tls-certificate` | admin | removes the uploaded certificate |
| `PUT /api/admin/tls-certificate/web` | admin | `{ "enabled", "redirect", "httpsUrl" }` (all optional): HTTPS of the panel and the redirect |
| `GET /api/admin/entra/settings`, `PUT ...` | admin, session only | shared settings: `{ "localLoginEnabled" }` (password sign-in for users) |
| `GET /api/admin/entra/tenants` | admin, session only | the configured Entra ID tenants (with `clientSecretConfigured` and `linkedAccounts`) |
| `POST /api/admin/entra/tenants`, `PUT .../tenants/{id}` | admin, session only | `{ "name", "tenantId", "clientId", "scopes", "redirectUri", "isEnabled" }` |
| `DELETE /api/admin/entra/tenants/{id}` | admin, session only | deletes a tenant (refused while accounts are linked to it) |
| `POST /api/admin/entra/tenants/{id}/test` | admin, session only | tests discovery of the tenant's metadata |
| `GET /api/admin/entra/links` | admin, session only | links of accounts |
| `PUT /api/admin/entra/links/{userId}` | admin, session only | `{ "tenantId", "expectedUpn", "objectId" }` (`tenantId` may be left out while one tenant exists; UPN or object ID at least) |
| `DELETE /api/admin/entra/links/{userId}` | admin, session only | unlink |

Certificate renewal from a script (administrator token; PowerShell 7):

```
Invoke-RestMethod https://mail-test.example/api/admin/tls-certificate -Method Post -Headers @{ Authorization = "Bearer $token" } -Form @{ file = Get-Item C:\Certificates\new.pfx; password = $pfxPassword }
```

An administrator token can replace the server certificate, so protect it like a password.

## Administration: audit, diagnostics, sessions, log, settings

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
| `GET /api/sessions?page=1&pageSize=5` | admin | SMTP sessions |
| `GET /api/sessions/{id}`, `GET /api/sessions/{id}/log` | admin | one session and its protocol log |
| `DELETE /api/sessions/{id}`, `DELETE /api/sessions/*` | admin | delete one or all sessions |
| `GET /api/serverlog`, `GET /api/serverlog/entries?level=&source=&search=` | admin | the log as text, or with `/entries` as a list |
| `GET /api/serverlog/sources` | admin | sources for the filter |
| `GET /api/serverlog/levels` | admin | levels for the filter |
| `DELETE /api/serverlog` | admin | clear the log |
| `GET /api/server` | signed in | server status and settings (secrets masked) |
| `POST /api/server` | admin | save settings (the Settings dialog); locked settings are refused |
| `GET /api/mailboxes` | signed in | mailboxes in your scope |
| `GET /api/clientsettings` | signed in | defaults for the web client (page size, dark mode and so on) |
| `GET /api/version` | signed in | version information |

## Error examples

| Situation | Response |
| --- | --- |
| Not signed in or wrong token | `401` |
| Missing role or permission | `403` |
| Wrong id or a message outside your scope | `404` |
| Invalid list parameter | `400` validation problem: `{ "errors": { "pageSize": ["..."] } }` |
| Duplicate folder name | `409` `{ "title": "A folder with this name already exists here.", "status": 409 }` |
| Stale `expectedVersion` | `409` |
| Relay off or blocked | `409` ("External relay and delivery are disabled" or "Blocked by relay rules") |
| Anti-forgery header missing (session, changing request) | `400` |

Unverified in a live run: exact property casing of some responses; the OpenAPI document of your server is authoritative.
