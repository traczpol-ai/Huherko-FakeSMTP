---
title: API overview
summary: Base address, formats, paging, errors and first calls of the REST API.
order: 10
keywords: api, rest, openapi, swagger, json, http, integracja, interfejs programistyczny
related: api-authentication, api-messages, api-browser, health-check
features: OBS.error_bodies, CONTRACT.response_schemas, API.sweep.boundary, API.sweep.admin_robustness, PROP.api_json_bodies, CONTRACT.inventory_current
---
Everything that the panel does is also available as a REST API.

## Addresses

| Address | Content |
| --- | --- |
| `/api/...` | the endpoints, on the same server and port as the panel |
| `/api/v1/swagger.json` | machine-readable description (OpenAPI) of this version |
| `/api` | Swagger page with the same description |
| [API browser](#/api-browser) | try calls in the panel, see [its article](wiki:api-browser) |

The description shows only operations that you may use.

## First calls

Create a [token](wiki:api-tokens) and set it once:

```bash
export TOKEN="fakesmtp_YOUR_API_TOKEN"
```

| Goal | Call |
| --- | --- |
| Newest five messages | `GET /api/messages?pageSize=5` |
| Search | `GET /api/messages?searchTerms=invoice` |
| Unread messages | `GET /api/messages/counts` |
| One message as a file | `GET /api/messages/{id}/download` |
| Delete test mail for everybody | `POST /api/messages/bulk/delete` |

```bash
curl -H "Authorization: Bearer $TOKEN" "http://127.0.0.1:5000/api/messages?searchTerms=invoice&pageSize=5"
```

PowerShell:

```powershell
Invoke-RestMethod "http://127.0.0.1:5000/api/messages?pageSize=5" -Headers @{ Authorization = "Bearer $env:TOKEN" }
```

## Wait for a message in a test

```python
import os, time, requests

base, headers = "http://127.0.0.1:5000", {"Authorization": "Bearer " + os.environ["TOKEN"]}

def wait_for(subject, seconds=30):
    end = time.time() + seconds
    while time.time() < end:
        r = requests.get(base + "/api/messages", params={"subject": subject, "pageSize": 1}, headers=headers)
        r.raise_for_status()
        if r.json()["results"]:
            return r.json()["results"][0]
        time.sleep(1)
    raise TimeoutError(subject)
```

Use a different subject for each test run, so that old messages do not match.

## Rules for all endpoints

- Bodies are JSON unless the endpoint names another format. Property names are in camelCase.
- Ids are GUIDs. User groups and object groups have numbers.
- Lists of messages contain `results`, `currentPage`, `pageCount`, `pageSize`, `rowCount`.
- Dates are ISO 8601.
- Replacing rules or a listener needs the `expectedVersion` of the last read, so that nobody overwrites the work of another person.

## Errors

| Code | Meaning |
| --- | --- |
| 200, 201, 202, 204 | done, created, accepted, done without content |
| 400 | wrong input |
| 401 | no valid token |
| 403 | role or permission is missing, or only a browser session is allowed |
| 404 | does not exist or is not visible for you |
| 409 | conflict |
| 413 | too large |
| 429 | too many requests; wait `Retry-After` seconds |

There are two forms of an error body:

```json
{ "errors": ["At most 20 active tokens per user. Revoke one first."] }
```

```json
{ "title": "A folder with this name already exists here.", "status": 409 }
```

Wrong parameters of a list give an object with one list for each field:

```json
{ "errors": { "pageSize": ["Page size must be 1 to 1000."] } }
```
