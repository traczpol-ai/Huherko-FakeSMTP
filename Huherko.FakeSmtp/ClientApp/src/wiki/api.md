# API guide

The server has a REST API for everything the web interface does. This page explains how to authenticate, the conventions that apply to every call and how to try calls in the API browser. Every endpoint with parameters, permissions and examples is in the [REST API reference](#/wiki/reference). The always-current machine-readable description is the OpenAPI document at `/api/v1/swagger.json`, with a Swagger page at `/api`.

## Authentication

Every call needs authentication. There are two ways:

| Way | How | Typical use |
| --- | --- | --- |
| Browser session | sign in on the web page; the browser keeps the session cookie `fakesmtp.auth` | the web interface and the API browser |
| API token | send `Authorization: Bearer fakesmtp_...` | scripts, CI, automation |

Create a token under "API tokens" in the user menu (see the [User guide](#/wiki/user?section=api-tokens)). It is valid 1 day up to the administrator's maximum (at most 365 days; default 90 unless changed), it is at least 64 characters long, at most 20 active per account, and it carries exactly the access of its owner.

### What a token cannot do

Endpoints that manage accounts and security accept **browser sessions only** (marked "session only" in the reference): users, user groups, access rules, object groups, relay rules, Entra settings, export permissions, API tokens and password change. A token works for IMAP, POP3 and SMTP only as the OAuth2 (XOAUTH2) access token.

### External clients use tokens only

Outside the web panel the API accepts **only API tokens**. A browser session (cookie) works for `/api/*` only when the request comes from the panel in a browser, which proves itself with the header `Sec-Fetch-Site` (the [API browser](#/wiki/api?section=api-browser) is part of the panel, so it works on your session). A script or HTTP library that sends the session cookie gets `401` with `WWW-Authenticate: Bearer`. This is an access rule, not a cryptographic barrier: a token has an expiry, can be revoked at any time and is audited with the channel `API`.

### What you see and can do

The API, with a token or in the panel, shows and does only what its user may: messages in the user's access scope (anything else is `404`), operations needing a role or permission answer `403`, and the description of the API (`api/v1/swagger.json`, used by the API browser) lists only the operations that the signed-in user may call. Settings endpoints return a reduced view to users who are not administrators (no accounts, relay credentials or validation scripts).

### Sessions and anti-forgery

Requests that change data and use the session cookie must send the anti-forgery token: the server sets a cookie `XSRF-TOKEN` and expects its value in the header `X-XSRF-TOKEN`; otherwise it answers 400. Calls with a bearer token need no such header. Sign in from a script like this (the first call fetches the cookie):

```
curl -c jar -s http://127.0.0.1:5000/api/account/me
curl -b jar -c jar -s -X POST http://127.0.0.1:5000/api/account/login -H "Content-Type: application/json" -H "X-XSRF-TOKEN: <value of the XSRF-TOKEN cookie>" -d '{"userName":"alice","password":"..."}'
```

For automation prefer tokens.

## Calling the API with a token

```
curl -H "Authorization: Bearer $TOKEN" "http://127.0.0.1:5000/api/messages?pageSize=20"
```

PowerShell:

```
Invoke-RestMethod http://127.0.0.1:5000/api/messages -Headers @{ Authorization = "Bearer $token" }
```

## Conventions

- Bodies are JSON (`Content-Type: application/json`) unless stated otherwise (uploads are `multipart/form-data`).
- Property names are camelCase in JSON. Identifiers are GUIDs, except user groups and object groups, which use numbers.
- **Scope**: you only get what your access rules, your own folders and your permissions allow. A message outside your scope answers 404, exactly like a missing one.
- **Status codes**: 200 success; 202 accepted (export job created); 400 invalid input; 401 not signed in or token invalid; 403 missing permission or role; 404 not found or not visible; 409 conflict (stale `expectedVersion`, name already used, relay blocked, start failure); 413 file too large.
- **Error bodies** come in two shapes: `{ "errors": ["text", ...] }` (account and administration calls) or an RFC 7807 problem object `{ "title": "...", "status": 409, ... }` (folders, rules, exports, messages). Invalid search or paging parameters give a validation problem with a list per field.
- **Optimistic locking**: replacing access rules, relay rules or a listener takes an `expectedVersion` from the previous read; a stale value answers 409, so two administrators cannot overwrite each other silently.
- **Paging**: lists of messages return `results`, `currentPage`, `pageCount`, `pageSize` and `rowCount`.
- Many responses carry `Cache-Control: no-store` when they contain account or security data.
- Mutating admin calls are written to the audit log, with the channel `API` when a token was used.

## API browser

The API browser (user menu, address `#/api-browser`) reads the OpenAPI document and lists every endpoint grouped by tag. Choose one, fill in the path and query parameters and the JSON body, and press Send.

- Requests go only to this server, with your current session. Addresses that could point elsewhere are refused.
- Requests other than GET need an explicit confirmation tick because they change real data.
- History (last 50 requests) and saved requests are stored only in your browser, separately for each account. Request bodies of sign-in, password, token and Entra endpoints are never stored; response bodies are never stored.
- File upload endpoints (multipart) cannot be used from the browser page; use `curl` for them.
- The API browser is a tab of the main page (and is also reachable at `#/api-browser`). The "?" link next to its title opens this section.

![API browser](wiki/apibrowser.png)

## Examples for external systems

Scripts and other systems must authenticate with an **API token**, never with a browser session. Create the token under "API tokens" in the user menu (or let an administrator create one for a dedicated account in the Users tab) and store it like a password. The API browser shows, under every request, ready-to-copy examples for curl, PowerShell, Python (requests), JavaScript (fetch) and C# (HttpClient). They contain this server's address and the placeholder `fakesmtp_YOUR_API_TOKEN`, and leave out bodies of sensitive requests. For routine automation use a dedicated account with only the access it needs, because a token sees exactly what its owner sees.

## Quick recipes

| Goal | Call |
| --- | --- |
| Count unread per mailbox | `GET /api/messages/counts` |
| Newest 5 messages | `GET /api/messages?pageSize=5` |
| Search for text | `GET /api/messages?searchTerms=invoice` |
| Download as EML | `GET /api/messages/{id}/download` |
| Start a CSV export | `POST /api/exports` with `{ "format": "csv", "mode": "all" }`, then poll `GET /api/exports/{id}` and download from `/download` |
| Delete test mail from the server | `POST /api/messages/bulk/delete` (needs the delete permission) |
