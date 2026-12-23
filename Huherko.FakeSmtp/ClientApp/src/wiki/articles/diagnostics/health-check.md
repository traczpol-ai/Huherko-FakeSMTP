---
title: Health check
summary: Address for monitoring systems, load balancers and Docker.
order: 60
keywords: health, monitoring, probe, docker, uptime, monitorowanie, sprawdzanie stanu
related: diagnostics-screen, install-docker, api-overview
features: OBS.health_endpoint
where: GET /api/health
access: everybody, without sign-in
requires: nothing
status: verified
---
## Step by step

1. Enter the address `http://SERVER:PORT/api/health` in your monitoring.
2. Expect the code `200`.
3. If the SMTP server matters, also check that the text `"smtp":"running"` is in the answer.

## Options and defaults

| Code | `status` | Meaning |
| --- | --- | --- |
| 200 | `ok` | program, database and SMTP work |
| 200 | `degraded` | no SMTP listener is running, for example because somebody stopped it |
| 503 | `unavailable` | the database cannot be reached |

## Example

```bash
curl -s http://127.0.0.1:5000/api/health
```

```json
{"status":"ok","smtp":"running"}
```

The Docker image uses this address for its own health check.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| `degraded` | start the SMTP server in the header, or look for the reason in the [listeners](wiki:listeners) |
| `503` | check the disk and the rights of the [data directory](wiki:data-directory) |
| No answer | the program is not running, or the panel listens on another address |

## Limitations

IMAP, POP3 and the free disk space are not checked.

## Security

The answer contains no version and no names.
