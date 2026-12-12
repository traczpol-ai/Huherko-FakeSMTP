# API guide

The server has a REST API. The full, always current description is the OpenAPI document at `api/v1/swagger.json` (Swagger page at `/api`). Every call needs authentication: either your browser session or an API token.

## Authentication

- **Session**: sign in on the web page; the browser keeps a cookie and sends an anti-forgery header for changing requests. The API browser does this for you.
- **API token**: create it under "API tokens" in the user menu and send it as `Authorization: Bearer <token>`. A token has the same access as its owner.

## Messages

| Request | Purpose |
| --- | --- |
| `GET /api/messages` | list and search messages in your scope (paged) |
| `GET /api/messages/{id}` | one message |
| `GET /api/messages/{id}/attachments` | attachment list with download addresses |
| `GET /api/messages/{id}/download` | the message as EML |

Details and parameters are in [api-messages](https://github.com/traczpol-ai/huherko-fakesmtp/blob/master/docs/api-messages.md) and in the OpenAPI document.

## Exports

| Request | Purpose |
| --- | --- |
| `POST /api/exports` | start an export; answers 202 with the job |
| `GET /api/exports` | your export jobs |
| `GET /api/exports/{id}` | status, progress, counts |
| `GET /api/exports/{id}/download` | the finished file |
| `DELETE /api/exports/{id}` | cancel a running job or delete a finished one |
| `GET /api/exports/options` | formats you may use and the column list |

Example request body:

```
{
  "format": "csv",
  "mode": "folders",
  "folders": ["Inbox"],
  "includeSubfolders": true,
  "columns": ["subject", "from", "receivedDate"],
  "options": { "delimiter": "semicolon", "bom": "true" }
}
```

## Using requests in external systems

Scripts and other systems must authenticate with an **API token** (header `Authorization: Bearer <token>`), never with a browser session. Create the token under "API tokens" in the user menu and store it like a password. The API browser shows, under every request, ready-to-copy examples for curl, PowerShell, Python, JavaScript and C#. They contain this server's address and the placeholder `fakesmtp_YOUR_API_TOKEN`; replace the placeholder with your token. Bodies of account, password, token, login and Entra requests are left out of the examples.

## API browser

The API browser (user menu, address `#/api-browser`) reads the OpenAPI document and lists every endpoint. Choose one, fill in the path and query parameters and the JSON body, and press Send. Notes:

- Requests go only to this server, with your current session. Addresses that could point elsewhere are refused.
- Requests other than GET need an explicit confirmation because they change real data.
- History (last 50 requests) and saved requests are stored only in your browser, separately for each account. Request bodies of sign-in, password and token endpoints are never stored; response bodies are never stored.
- File upload endpoints cannot be used from the browser page.

![API browser](wiki/apibrowser.png)
