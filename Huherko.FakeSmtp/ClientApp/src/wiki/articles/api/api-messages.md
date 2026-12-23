---
title: API: messages
summary: Endpoints to list, search, read, mark, move, delete, send, import and share messages.
order: 40
keywords: api, messages, list, search, send, relay, import, export, delete, bulk, wiadomości, wyszukiwanie, wysyłanie
related: api-overview, api-authentication, search-messages, relay-messages, import-messages
features: CONTRACT.message_detail_schema, PROP.api_list_inputs, SMTP.eml_roundtrip, E2E.full_lifecycle, IDEM.delete_message, IDEM.mark_read
---
Access: **user** = every signed-in account, session or [token](wiki:api-authentication); **perm** = needs the named permission; **admin** = administrator, session or token; **session only** = only in the browser session of the panel, a token gets `403`.

You get only messages that you may see; everything else is `404`.

## List and search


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

```bash
curl -H "Authorization: Bearer $TOKEN" "http://127.0.0.1:5000/api/messages?folderName=INBOX&unread=true&sortColumn=receivedDate&pageSize=20"
```

Response (shortened):

```json
{
  "results": [
    { "id": "7d0c...", "from": "robot@build.example.com", "to": ["alice@example.com"], "deliveredTo": "alice@example.com",
      "receivedDate": "2026-12-12T08:15:00Z", "subject": "Build 42 finished", "attachmentCount": 1,
      "isUnread": true, "isRelayed": false, "hasWarnings": false }
  ],
  "currentPage": 1, "pageCount": 1, "pageSize": 20, "rowCount": 1
}
```

## Read

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/messages` | user | paged list (parameters above) |
| `GET /api/messages/new` | user | messages newer than `lastSeenMessageId`; parameters `lastSeenMessageId`, `mailboxName`, `pageSize` (default 50) |
| `GET /api/messages/counts` | user | message and unread counts per mailbox and folder |
| `GET /api/messages/folders` | user | folder paths available to the caller (for a user: their own folders) |
| `GET /api/messages/{id}` | user | full message: headers, parts, warnings, relay state |
| `GET /api/messages/{id}/attachments` | user | `partId`, `fileName`, `contentType`, `contentId`, `isInline`, `size`, `url` |
| `GET /api/messages/{id}/part/{partId}/content` | user | content of a part; `?download=true` makes it an attachment download |
| `GET /api/messages/{id}/part/{partId}/source` | user | decoded source of a part |
| `GET /api/messages/{id}/part/{partId}/raw` | user | encoded source of a part |
| `GET /api/messages/{id}/html` | user | sanitised HTML body; `?sanitize=false` is allowed for administrators only (403 otherwise) |
| `GET /api/messages/{id}/plaintext` | user | plain text body |
| `GET /api/messages/{id}/source` | user | decoded source of the message |
| `GET /api/messages/{id}/raw` | user | source exactly as received |
| `GET /api/messages/{id}/download` | user | the message as `.eml` |
| `GET /api/messages/{id}/msg` | user | the message as Outlook `.msg` |

## Mark, move and delete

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

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{"ids":["7d0c..."],"read":true}' http://127.0.0.1:5000/api/messages/bulk/markRead
```

## Send and relay

Only for administrators, and only what the [relay rules](wiki:relay-rules) allow.

| Request | Access | Purpose |
| --- | --- | --- |
| `POST /api/messages/send` | admin | sends a new message. Query: `to`, `cc`, `bcc`, `from`, `subject`, `deliverToAll`, and repeated `header=Name: value`. Body: HTML (`Content-Type: text/html`) or multipart with `bodyHtml` and `attachments`. 400 for reserved or invalid headers (From, To, Subject, Received, DKIM-Signature and similar), 409 when relay is off or blocked by rules |
| `POST /api/messages/{id}/reply` | admin | same parameters, replies to a message |
| `POST /api/messages/send/raw` | admin | body is a whole `.eml` (`Content-Type: message/rfc822`, up to 50 MB); optional `from` (envelope sender) and `to` (envelope recipients, comma-separated). Every sender (envelope, From, Sender) and every recipient must pass the relay rules. 200, 400, 403, 409 |
| `POST /api/messages/{id}/relay` | admin | body `{ "overrideRecipientAddresses": ["a@x"] }` (optional); 409 when relay is off or blocked |
| `POST /api/messages/bulk/relay` | admin | body `{ "ids": [...], "overrideRecipientAddresses": [...] }`; returns `results` with `id`, `status` (`relayed`, `blocked`, `failed`, `notFound`) and `detail` |
| `PUT /api/messages?mailboxName=Default&folderName=INBOX` | admin | body is a raw `.eml`; the mailbox and folder must exist (400 otherwise); audited as `message.imported` |

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: text/html" --data '<p>Body</p>' "http://127.0.0.1:5000/api/messages/send?from=qa@example.com&to=dev@example.org&subject=Test&deliverToAll=false&header=X-Test-Run%3A%2042"
```

## Import, share and quick export

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/messages/import/targets` | user | users and groups who can be given access on import |
| `POST /api/messages/import` | user | multipart: `files` (one or more `.eml` or `.msg`, each up to 25 MB), `userIds`, `groupIds`, `folder` (one of your folder paths). Returns `results` per file, `imported` and `failed`; a bad file never stops the rest |
| `GET /api/messages/{id}/shares` | owner, admin | who has access to an imported message (others get `404`) |
| `POST /api/messages/{id}/shares` | owner, admin | `{ "userIds": [...], "groupIds": [...] }` gives access; repeating a grant is ignored; unknown or disabled users and groups give `400` |
| `DELETE /api/messages/{id}/shares/{grantId}` | owner, admin | revokes one grant at once (web, API, IMAP, POP3, exports); the owner's own access cannot be revoked |
| `POST /api/messages/export` | user | quick EML or MSG export: `{ "ids": [...up to 200], "format": "eml" }`; one message returns a file, several a ZIP |

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -F "files=@mail1.eml" -F "files=@mail2.msg" -F "folder=Archive" http://127.0.0.1:5000/api/messages/import
```
