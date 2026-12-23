# Log files for Wazuh, Splunk, Elastic and other systems

Huherko FakeSMTP can write every log also to files, so that a log collector can send them to a central system (SIEM). The logs in the panel stay as they are. The function is **off by default**; an administrator turns it on in **Settings > Log files**. The decision is recorded as ADR-093.

The application only writes files. It does not send them over the network; that is the job of the collector (Wazuh agent, Splunk forwarder, Filebeat and so on).

## Turning it on

Settings (gear) > **Log files** > **Write logs to files**, choose the format, **Save**. No restart is needed and the mail servers keep running.

| Setting | Command line | Default | Meaning |
|---|---|---|---|
| `FileLogEnabled` | `--filelog` | `false` | write the files |
| `FileLogFormat` | `--filelogformat=` | `Json` | `Json`, `Ecs`, `Gelf`, `Cef` or `Leef`; one format at a time |
| `FileLogDirectory` | `--filelogdirectory=` | `logs` in the data directory | the folder; **not** changeable in the panel or the API, only here |
| `FileLogRetentionDays` | `--filelogretentiondays=` | 30 | archived files older than this are deleted (1-3650) |
| `FileLogMaxFileSizeMb` | `--filelogmaxfilesize=` | 50 | a larger file moves to the archive (1-1024) |
| `FileLogMaxTotalSizeMb` | `--filelogmaxtotalsize=` | 1024 | disk space for all files; the oldest archived files are deleted first |

The settings are in the section `ServerOptions` of `appsettings.json`; environment variables are `ServerOptions__FileLogEnabled` and so on. The folder with the Windows service is `C:\ProgramData\HuherkoFakeSMTP\logs`.

## The files

| File | Contents |
|---|---|
| `fakesmtp-server` | server log: start, stop, mail received, errors; also the notes `file_log.enabled`, `file_log.disabled` and `file_log.events_dropped` |
| `fakesmtp-audit` | [audit log](audit.md): sign-ins, accounts, permissions, settings |
| `fakesmtp-read` | read log: who read which message |
| `fakesmtp-smtp-session` | one event for each finished SMTP session: address, duration, number of messages, error |
| `fakesmtp-csp` | Content-Security-Policy violations in the panel |

- One event is one line in UTF-8, at most 60,000 bytes; longer values are cut.
- The file that is being written always has the same name. When it is full or a new day (UTC) begins, it is **renamed** to `archive/fakesmtp-<log>-<date>.<number>.<extension>` and a new file takes its place. Point the collector at the folder itself and **not** at `archive`.
- After a change of the format the files in the earlier format stay until the next day and then move to the archive.
- Turning the function off does not delete anything. Old files are still deleted by age and size.
- The event `settings.updated` with the login of the administrator who turned the files off is still written.
- **Diagnostics** shows the state, the folder, the number of written and lost events and the last error. If the folder cannot be written, the application keeps working, keeps up to 20,000 events in memory and tries again.

### What the files contain

Logins, IP addresses, e-mail addresses (also envelope recipients) and subjects: what an administrator sees in the panel. They never contain passwords, tokens, message text, attachments or the transcript of an SMTP session. Treat the files and the system that receives them accordingly.

On Windows the folder inherits the permissions of the data directory (SYSTEM, Administrators and the service account). On Linux the files get mode `0640` and the folder `0750`. A folder of your own needs suitable permissions: the service account must be able to write, the collector to read.

## Which format

| System | Format | Files |
|---|---|---|
| **Wazuh** 4.x and 5.x | `Json` | `fakesmtp-*.json` |
| **Splunk** | `Json` | `fakesmtp-*.json` |
| **Grafana Loki** (Alloy) | `Json` | `fakesmtp-*.json` |
| **Microsoft Sentinel** (Azure Monitor Agent) | `Json` | `fakesmtp-*.json` |
| **Elastic**, **OpenSearch** | `Ecs` (Elastic Common Schema) | `fakesmtp-*.ecs.ndjson` |
| **Graylog** | `Gelf` 1.1 | `fakesmtp-*.gelf.ndjson` |
| **ArcSight** and others that read CEF | `Cef` | `fakesmtp-*.cef.log` |
| **IBM QRadar** | `Leef` 2.0 | `fakesmtp-*.leef.log` |

What was checked: the rules and the collection were run with a real **Wazuh 4.14.9** manager, also while a file was moved to the archive. The other formats are tested against their published specifications, **not** with an installed product; treat the configurations below as a starting point.

### Fields of the format `Json`

Flat, without nested objects: `timestamp` (UTC), `hostname`, `product` (always `huherko-fakesmtp`), `product_version`, `log_type` (`server`, `audit`, `read`, `smtp-session`, `csp`), `severity` (`debug`, `information`, `warning`, `error`, `critical`), `event_action` (for example `auth.login.failed`), `outcome` (`success`, `failure`, `denied`), `srcip`, `user_name`, `user_id`, `channel`, `target_type`, `target_id`, `target_name`, `logger`, `detail_*` (depends on the event), `message`, `exception`. Empty fields are left out.

```json
{"timestamp":"2026-12-23T07:43:33.985Z","hostname":"srv1","product":"huherko-fakesmtp","product_version":"3.3.0","log_type":"audit","severity":"warning","event_action":"auth.login.failed","outcome":"failure","srcip":"192.0.2.10","channel":"Web","detail_reason":"unknown_user","message":"auth.login.failed Failure"}
```

## Wazuh

1. Turn the files on in FakeSMTP with the format **JSON** first, so that the files exist.
2. On the computer with FakeSMTP, add the block from [`deploy/wazuh/agent-windows.conf`](../deploy/wazuh/agent-windows.conf) or [`agent-linux.conf`](../deploy/wazuh/agent-linux.conf) to `ossec.conf` of the Wazuh agent and restart the agent:

   ```xml
   <localfile>
     <log_format>json</log_format>
     <location>C:\ProgramData\HuherkoFakeSMTP\logs\fakesmtp-*.json</location>
   </localfile>
   ```

3. On the Wazuh **4.x** manager, copy [`deploy/wazuh/fakesmtp_rules.xml`](../deploy/wazuh/fakesmtp_rules.xml) to `/var/ossec/etc/rules/` (owner `wazuh:wazuh`) and restart `wazuh-manager`.
4. Sign in to FakeSMTP with a wrong password. The dashboard shows an alert of rule 117111.

| Rule | Level | Event |
|---|---|---|
| 117110 | 3 | sign-in |
| 117111 | 5 | failed sign-in |
| 117112 | 8 | account locked |
| 117113 | 10 | 8 failed sign-ins from one address in 2 minutes (MITRE T1110) |
| 117120, 117121 | 5, 10 | account or permission change; administrator recovered on the command line |
| 117122 | 5 | settings change |
| 117130, 117131 | 4 | administrator read messages outside their own scope; data export |
| 117140, 117141 | 5, 7 | CSP violation; error in the server log |
| 117142 | 8 | log files switched off or events lost |

Other events have level 0: they arrive, but give no alert. Change the ids if 117100-117199 are taken in your installation.

Good to know:

- **Wazuh 5** replaced the rule engine and does not read XML rules. The agent collects the files in the same way, but the rules have to be converted with the migration tool of Wazuh or written again there. This was not tested.
- An agent on Linux starts to read a file that it finds while running **at the end**, and looks for new files about once a minute. This is why the files are created at once and keep their names. Do not add `archive` to the configuration.
- The agent notices a moved file about once a minute as well. If the files fill up **more often than that**, one of them can be missed, so do not set the size too small; with 50 MB this needs hundreds of thousands of events in a minute.
- With heavy traffic the server log can exceed the event limit of the agent (`agent buffer`, by default 500 events per second). List only the files that you need in this case, for example `fakesmtp-audit.json` and `fakesmtp-read.json`.

## Splunk

`inputs.conf` and `props.conf` of the universal forwarder (`props.conf` belongs on the forwarder, because the JSON is parsed there):

```ini
[monitor://C:\ProgramData\HuherkoFakeSMTP\logs\fakesmtp-*.json]
sourcetype = huherko:fakesmtp
index = main

# props.conf
[huherko:fakesmtp]
INDEXED_EXTRACTIONS = json
KV_MODE = none
TIMESTAMP_FIELDS = timestamp
TZ = UTC
```

## Elastic and OpenSearch

Format `Ecs`. Filebeat:

```yaml
filebeat.inputs:
  - type: filestream
    id: huherko-fakesmtp
    paths: ['C:\ProgramData\HuherkoFakeSMTP\logs\fakesmtp-*.ecs.ndjson']
    parsers:
      - ndjson:
          target: ""
          overwrite_keys: true
          add_error_key: true
```

For OpenSearch use a collector that can send to it, for example Fluent Bit (`tail` input with a JSON parser) or Data Prepper.

## Graylog

Format `Gelf`. The files hold one GELF message for each line. Send them with a collector to a **GELF HTTP** input (one request for each line) or a **GELF TCP** input with the frame delimiter set to a line break (turn off *Null frame delimiter*).

## Grafana Loki

Grafana Alloy (Promtail has reached its end of life):

```alloy
local.file_match "fakesmtp" {
  path_targets = [{ __path__ = "/path/to/data/logs/fakesmtp-*.json", job = "fakesmtp" }]
}
loki.source.file "fakesmtp" {
  targets    = local.file_match.fakesmtp.targets
  forward_to = [loki.process.fakesmtp.receiver]
}
loki.process "fakesmtp" {
  stage.json {
    expressions = { ts = "timestamp", log_type = "", severity = "" }
  }
  stage.timestamp {
    source = "ts"
    format = "RFC3339Nano"
  }
  stage.labels {
    values = { log_type = "", severity = "" }
  }
  forward_to = [loki.write.default.receiver]
}
loki.write "default" {
  endpoint { url = "http://loki:3100/loki/api/v1/push" }
}
```

## Microsoft Sentinel

Create a custom table and a data collection rule of the type **Custom JSON logs** with the pattern `C:\ProgramData\HuherkoFakeSMTP\logs\fakesmtp-*.json`. The column names have to be the same as the field names above. Fill in `TimeGenerated` in the transformation:

```kusto
source | extend TimeGenerated = todatetime(timestamp)
```

## QRadar and ArcSight

`Leef` (LEEF 2.0, separated by tabs) and `Cef` (CEF:0). Read the files with a log file source or a connector. The lines have no syslog header, so set the name of the log source in the collector. The event id is the action, for example `auth.login.failed`; the severity goes from 1 to 10. In CEF the fields without a standard name are in `cs1`-`cs6` with labels.
