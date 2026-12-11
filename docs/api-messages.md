# REST API: browsing messages

All endpoints are scoped to the caller: a user sees only messages allowed by their access rules, grants and own folders. Anything outside the scope answers `404`, exactly like a missing message. Authenticate with the browser session or with `Authorization: Bearer fakesmtp_...` (API token). The OpenAPI document is served at `/api/v1/swagger.json` (Swagger UI at `/api`).

| Method and path | Purpose |
| --- | --- |
| `GET /api/messages` | Paged list. Parameters: `searchTerms`, `mailboxName`, `folderName`, `sortColumn`, `sortIsDescending`, `page`, `pageSize`, plus the structured search fields (from, to, subject, dates, `unread`, ...). Invalid values return `400` with a per-field error list. |
| `GET /api/messages/{id}` | Message with headers and parts. |
| `GET /api/messages/{id}/attachments` | Flat list of attachments: `partId`, `fileName`, `contentType`, `contentId`, `isInline`, `size`, `url`. |
| `GET /api/messages/{id}/part/{partId}/content` | Part content (`?download=true` for an attachment). |
| `GET /api/messages/{id}/html`, `/plaintext`, `/raw`, `/source` | Body representations. |
| `GET /api/messages/{id}/download` | EML. |
| `GET /api/messages/{id}/msg` | Outlook MSG. |
| `POST /api/messages/export` | EML/MSG export of up to 200 ids (ZIP for more than one). |
| `GET /api/mail/folders` | The caller's own folders. |

`unread=true|false` is evaluated against the caller's own read state, not other users'.
