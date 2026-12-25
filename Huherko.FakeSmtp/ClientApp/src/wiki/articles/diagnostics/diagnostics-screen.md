---
title: Diagnostics screen
summary: State of the servers, database, storage, retention and log files, with warnings.
order: 10
admin: true
keywords: diagnostics, status, warnings, version, memory, diagnostyka, stan serwera, ostrzeżenia
related: troubleshooting, health-check, retention, log-files, diagnostics-export
features: UI.audit_diagnostics_screens, CONFIG.port_conflict, CONFIG.file_logs_restart
where: Monitoring, Diagnostics
access: Administrator
requires: nothing
status: verified
---
Open this page first when something does not work. It contains no passwords, tokens or messages.

![Diagnostics](wiki/diagnostics.png)

## Step by step

1. Open **Monitoring**, **Diagnostics**.
2. Read the warnings at the top. "No problems detected" means that no check found anything.
3. Look at **Listeners**: every server that you need has to be running.
4. After a crash or a restore press **Check database**.

## Options and defaults

| Section | Content |
| --- | --- |
| Application | version, runtime, uptime, memory, servers, state of the relay |
| Database and data | location, file size, last migration, number of messages, users, rules and sessions |
| Retention | schedule, last run, storage limit |
| Audit log | number of entries, oldest and newest, failed sign-ins in 24 hours, write failures |
| Log files | state, folder, format, written and lost events, last error |
| Listeners | address, TLS, state, last error |

| Button | Effect |
| --- | --- |
| Refresh | reads the values again |
| Run retention now | deletes at once what the [retention](wiki:retention) allows to delete |
| Check database | quick check of the SQLite file; changes nothing |

## Example

After a change of ports the row IMAP shows `Failed` with "AddressAlreadyInUse": another program has the port. Choose another one in Settings, **IMAP Server**.

## Problems and fixes

| Warning | Fix |
| --- | --- |
| External relay and delivery are enabled | correct if you want it; otherwise [switch relay off](wiki:relay) |
| Relay is enabled, but no relay rules are defined | add [rules](wiki:relay-rules) or switch it off |
| IMAP or POP3 accepts passwords without TLS | an administrator turned the encryption off: switch on [TLS](wiki:mail-tls) or limit the address |
| Anonymous access is enabled | switch off `ImapAllowAnonymous` or `Pop3AllowAnonymous` |
| Audit log retention is disabled | set a number of days |
| Message storage exceeds the configured limit | raise it or delete the oldest messages |
| Passwords in the `Users` list | [import the users](wiki:users#import-old-smtp-users) |
| Log files cannot be written | check the folder and its rights |

## Limitations

The page shows one moment and draws no history. For a permanent supervision use the [health check](wiki:health-check).

## Security

The page shows paths and addresses of the server, so do not publish a picture of it.
