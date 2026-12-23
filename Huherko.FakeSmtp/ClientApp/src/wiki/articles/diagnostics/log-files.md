---
title: Log files
summary: Write all logs to files for Wazuh, Splunk, Elastic, Graylog, Sentinel or QRadar.
order: 50
admin: true
keywords: siem, wazuh, splunk, elastic, graylog, loki, sentinel, qradar, cef, leef, gelf, ecs, pliki logów, dzienniki
related: server-log, audit-log, read-log, server-settings
features: CONFIG.file_logs, CONFIG.file_logs_switch, CONFIG.file_logs_formats, CONFIG.file_logs_validation, CONFIG.file_logs_restart, CONFIG.file_logs_cli, CONFIG.file_logs_cli_recovery, CONFIG.file_logs_rotation, CONFIG.wazuh_rules, SEC.file_logs_no_secrets, UI.file_logs_form
where: Settings, Log files
access: Administrator
requires: free disk space and rights to write in the folder
status: partly-verified
statusNote: The collection and the rules were tested with Wazuh 4.14.9. The other formats were checked against their specifications, not with an installed product.
---
The program writes files only. A collector, for example the Wazuh agent, sends them on.

## Step by step

1. Open Settings, **Log files** and switch on **Write logs to files**.
2. Choose the format for your system and press **Save**. A restart is not necessary.
3. Check in [Diagnostics](wiki:diagnostics-screen) that the state is good.
4. Add the files of the folder to your collector, but not the folder `archive`.

## Options and defaults

| Field | Default | Setting |
| --- | --- | --- |
| Write logs to files | off | `ServerOptions:FileLogEnabled` |
| Format | JSON | `ServerOptions:FileLogFormat` |
| Delete archived files older than | 30 days | `ServerOptions:FileLogRetentionDays` |
| Start a new file at | 50 MB | `ServerOptions:FileLogMaxFileSizeMb` |
| Disk space for all log files | 1024 MB | `ServerOptions:FileLogMaxTotalSizeMb` |
| Folder, only in the configuration | `logs` in the data directory | `ServerOptions:FileLogDirectory` |

| System | Format | Files |
| --- | --- | --- |
| Wazuh, Splunk, Grafana Loki, Microsoft Sentinel | JSON | `fakesmtp-*.json` |
| Elastic, OpenSearch | ECS | `fakesmtp-*.ecs.ndjson` |
| Graylog | GELF | `fakesmtp-*.gelf.ndjson` |
| ArcSight | CEF | `fakesmtp-*.cef.log` |
| QRadar | LEEF | `fakesmtp-*.leef.log` |

| File | Content |
| --- | --- |
| `fakesmtp-server` | [server log](wiki:server-log) |
| `fakesmtp-audit` | [audit log](wiki:audit-log) |
| `fakesmtp-read` | [read log](wiki:read-log) |
| `fakesmtp-smtp-session` | one line for each finished [SMTP session](wiki:sessions), without the conversation |
| `fakesmtp-csp` | blocked content of the panel |

One event is one line. A full file, and every file at midnight UTC, moves to `archive`.

## Example

Wazuh agent on Windows, file `ossec.conf`:

```xml
<localfile>
  <log_format>json</log_format>
  <location>C:\ProgramData\HuherkoFakeSMTP\logs\fakesmtp-*.json</location>
</localfile>
```

Copy `deploy/wazuh/fakesmtp_rules.xml` of the project to `/var/ossec/etc/rules/` on the Wazuh 4 manager and restart it. A sign-in with a wrong password then gives the alert 117111.

A line of the audit file:

```json
{"timestamp":"2026-12-23T07:43:33.985Z","hostname":"srv1","product":"huherko-fakesmtp","log_type":"audit","severity":"warning","event_action":"auth.login.failed","outcome":"failure","srcip":"192.0.2.10","channel":"Web","message":"auth.login.failed Failure"}
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| No files appear | look at the last error in Diagnostics; the service account needs to write in the folder |
| Events are lost | the disk is full or too slow; up to 20,000 events wait in memory |
| Files of the old format remain | they move to the archive on the next day |
| The collector reads events twice | it also reads `archive`: remove it from the configuration |

## Limitations

One format at a time. Wazuh 5 does not read the rule file of Wazuh 4; the rules have to be converted, which was not tested.

## Security

The files contain logins, IP addresses, mail addresses and subjects, but no passwords, tokens or message texts. Protect the folder and the system that receives them. The folder cannot be changed in the panel, so that an administrator of the panel cannot write to any place of the disk.
