---
title: API: folders, mail rules and exports
summary: Endpoints for your own folders and mail rules, and for export jobs and templates.
order: 50
keywords: api, folders, rules, export job, template, foldery, reguły, eksport
related: api-overview, folders, mail-rules, export-messages, export-formats
features: EXPORT.modes, EXPORT.validation, TASKS.export_jobs, IDEM.folders
---
Access: **user** = every signed-in account, session or [token](wiki:api-authentication); **perm** = needs the named permission; **admin** = administrator, session or token; **session only** = only in the browser session of the panel, a token gets `403`.

## Folders and mail rules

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

```json
{
  "name": "Build robots",
  "priority": 0,
  "isEnabled": true,
  "stopProcessing": true,
  "matchAll": true,
  "conditions": [ { "field": "SenderDomain", "operator": "Equals", "value": "build.example.com" } ],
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
| `PUT /api/exports/templates/{id}` | user | change |
| `DELETE /api/exports/templates/{id}` | user | delete |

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

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{"format":"csv","mode":"folders","folders":["INBOX"],"includeSubfolders":true,"columns":["subject","from","receivedDate"],"options":{"delimiter":"semicolon","bom":"true"}}' http://127.0.0.1:5000/api/exports
curl -H "Authorization: Bearer $TOKEN" http://127.0.0.1:5000/api/exports/<id>
curl -H "Authorization: Bearer $TOKEN" -o export.csv http://127.0.0.1:5000/api/exports/<id>/download
```

Column keys: `id`, `messageId`, `from`, `fromEmail`, `to`, `toEmails`, `cc`, `bcc`, `subject`, `sentDate`, `receivedDate`, `size`, `folder`, `isRead`, `isFlagged`, `categories`, `attachmentCount`, `attachmentNames`, `attachmentSizes`, `attachmentTypes`, `senderIp`, `senderDomain`, `recipientDomains`, `relayed`, `relayTo`, `relayDate`, `relayError`, `bodyText`, `bodyHtml`. Limits (configuration): 100000 messages per job, 2 concurrent jobs, files kept 24 hours.
