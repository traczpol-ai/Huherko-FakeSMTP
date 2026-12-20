# Anonymised diagnostics export

`tools/diagnostics/Export-FakeSmtpDiagnostics.ps1` answers "what happened to the server between time X and time Y" and produces one
ZIP you can share without leaking names, addresses or secrets. It was written for the soak anomaly at about 1190 minutes
(memory fell from 464 to 223 MB, SMTP errors rose, acknowledged messages were missing): was the server process restarted or killed?

It only reads. It needs PowerShell 7 and, for the Event Log and service data, Windows. Copy the whole `tools/diagnostics` folder
(the script uses `FakeSmtpDiagnostics.psm1` next to it) to the computer that runs the server and run it there, as an administrator
if you want the System log and service recovery settings.

## Run it

```powershell
$env:FAKESMTP_API_TOKEN = '<administrator token>'   # panel: Account > API tokens
.\Export-FakeSmtpDiagnostics.ps1 -From '2026-12-20 10:00' -To '2026-12-20 13:00' `
    -BaseUrl http://localhost:5000 `
    -SoakSamples D:\soak\soak-samples.csv -SoakResults D:\soak\soak-results.json
.\Export-FakeSmtpDiagnostics.ps1 -From '2026-12-20 10:00' -To '2026-12-20 13:00' -WhatIf   # plan only, nothing read or written
```

Times are local to the computer. For the soak that started 2026-12-19 15:33 local, minute 1190 is about 11:23 on 2026-12-20, so a
range of 10:00-13:00 covers it. Without `-From` the last `-Hours` hours (24) are used; without `-To`, now.

| Parameter | Meaning |
|---|---|
| `-From`, `-To`, `-Hours` | time range (local time) |
| `-BaseUrl`, `-ApiToken` | panel address and token (or `FAKESMTP_API_TOKEN`); without them the API part is skipped |
| `-ServiceName`, `-ProcessName` | `HuherkoFakeSMTP`, `Huherko.FakeSmtp` |
| `-SoakSamples`, `-SoakResults` | `soak-samples.csv` and `soak-results.json` of the run ([soak-test.md](soak-test.md)) |
| `-OutDir` | where the ZIP goes (default `.\diagnostics-out`) |
| `-PseudonymKey` | any text; the same key gives the same pseudonyms in two packages so they can be compared |
| `-MaxEvents` | cap per Event Log and for the server log (default 2000) |
| `-SkipCertificateCheck`, `-SkipEventLog`, `-KeepFolder` | self-signed HTTPS, no Event Log, keep the unpacked folder |

## What is in the ZIP

| File | Content |
|---|---|
| `summary.md` | what the data says (restart, crash, low memory, memory drops), the timeline, which sources worked |
| `timeline.csv` | all events of all sources sorted by time |
| `eventlog.json` | Application log (source `HuherkoFakeSMTP`, .NET Runtime, Application Error, WER entries that mention Huherko) and System log (Service Control Manager start/stop/crash/recovery, unexpected shutdown 41/6008, restart/shutdown 1074/6005/6006, Windows Update install, low memory 2004) |
| `environment.json` | computer memory, last boot, service state and recovery settings, process start time, memory, handles |
| `api-version.json`, `api-server-settings.json`, `api-diagnostics.json`, `server-log.json`, `api-sessions-count.json` | answers of the API for the range |
| `soak-samples-range.csv`, `soak-rss-drops.json`, `soak-results-summary.json` | the soak rows of the range, every memory drop of 30 % or more in the whole file, the result summary without samples |
| `manifest.json` | sources and their status, anonymisation counts |

The **server log is kept in memory**: a restart clears it, so after a restart it shows only the time since the start. The Windows
Event Log and the process start time are the persistent evidence. If the soak machine was restarted by Windows Update, event 1074
and the update events show it.

## Anonymisation

Always on, not switchable. Replaced by labels such as `host-1a2b3c4d`, `email-...`, `ip-...`, `url-...`, `user-...`, `sid-...`
(the same value always gives the same label, so lines can be correlated): e-mail addresses, URLs, IPv4/IPv6 and MAC addresses,
the computer, domain and user names of the machine, the host of `-BaseUrl`, SIDs (well-known ones stay), `C:\Users\<name>` paths,
`\\server\` shares and dotted host names. Replaced by `<secret>` / `<redacted>` / `<content>`: the API token, `Bearer`/`Basic` credentials,
JWTs, values after `password=`, `token:` and similar, long hex or base64 strings, settings whose key looks secret (password,
token, key, connection string, certificate, thumbprint, cookie), and message `Subject:`/`Body:` text. Kept: time stamps, levels,
ports, versions, counts, class names.

Before the ZIP is written, every file is scanned for the real computer, user and domain names, the token and any e-mail address; if
one is found the script stops without writing anything. Still, read `summary.md` once before you send the package: free text in logs
can hold things no pattern knows (for example a company name in an exception).

## Tests

`tools/diagnostics/tests/FakeSmtpDiagnostics.Tests.ps1` (Pester 5): anonymisation rules, range handling, memory-drop detection, and an end-to-end run
against a mock API. It runs in the `scripts` job of the Windows workflow.
