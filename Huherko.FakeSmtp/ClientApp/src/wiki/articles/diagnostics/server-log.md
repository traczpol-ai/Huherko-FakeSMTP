---
title: Server log
summary: What the program reports about itself; filter by level, source and time.
order: 20
admin: true
keywords: log, errors, warnings, level, dziennik serwera, logi, błędy
related: log-files, audit-log, sessions, troubleshooting
features: OBS.server_log_api, OBS.startup_log, OBS.no_secrets_in_logs, UI.log_screens
where: Monitoring, Server Log
access: Administrator
requires: nothing
status: verified
---
## Step by step

1. Open **Monitoring**, **Server Log**.
2. Choose the level "Error" or "Warning".
3. Type a word from the error message or an address into the search.
4. If the event is older than one day, enter more days or a period.

## Options and defaults

| Element | Default | Meaning |
| --- | --- | --- |
| Level, Source | all | severity and part of the program |
| days | 1 | up to 31 |
| From, To | empty | exact period; replaces the number of days |
| Auto-scroll | on | follows new entries |
| Refresh, Clear | | load again; empty the log |
| Download CSP reports | | see [Panel protection](wiki:panel-protection) |

The log is in memory: at most 10,000 entries, and it is empty after a restart.

The program also writes to its standard output and, as a Windows service, important events to the Windows event log (source `HuherkoFakeSMTP`).

## Example

A relayed message does not arrive. Search for the address of the recipient: the entry of the failed delivery contains the answer of the target server.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The entries of yesterday are missing | the program was restarted; use the Windows event log or switch on [log files](wiki:log-files) |
| Too many entries | choose a level or a source |

## Limitations

The log cannot be downloaded in the panel; the API returns it with `GET /api/serverlog`.

## Security

The log can contain mail addresses, IP addresses and logins. Passwords and tokens are not written.
