---
title: Anonymised diagnostics export
summary: Script that collects logs and state without names, addresses and secrets.
order: 90
admin: true
keywords: support, zip, anonymised, powershell, pakiet diagnostyczny, anonimizacja, zgłoszenie błędu
related: troubleshooting, diagnostics-screen, server-log
features: CLI.diagnostics_export
where: script tools/diagnostics/Export-FakeSmtpDiagnostics.ps1
access: administrator of the computer and an API token of an administrator
requires: PowerShell 7
status: partly-verified
statusNote: Tested automatically on a Windows build server, not on a computer of a customer.
---
## Step by step

1. Copy the folder `tools/diagnostics` of the project to the server.
2. Create an [API token](wiki:api-tokens) as an administrator.
3. Run the script for the time of the problem. The local time of the computer is used.
4. Read `summary.md` in the ZIP file before you send it.

## Options and defaults

| Parameter | Default | Meaning |
| --- | --- | --- |
| `-From`, `-To` | last 24 hours | period |
| `-Hours` | 24 | length if `-From` is missing |
| `-BaseUrl` | none | address of the panel; without it the API is left out |
| `-ApiToken` | variable `FAKESMTP_API_TOKEN` | token |
| `-OutDir` | `.\diagnostics-out` | folder for the ZIP file |
| `-MaxEvents` | 2000 | entries of each event log |
| `-PseudonymKey` | random | the same key gives the same labels in two packages |
| `-SkipEventLog`, `-SkipCertificateCheck`, `-KeepFolder` | off | no event log; self-signed HTTPS; keep the files |
| `-SoakSamples`, `-SoakResults` | none | files of a long-running test |
| `-ServiceName`, `-ProcessName` | names of the program | for a renamed service |
| `-WhatIf` | off | shows the plan only |

## Example

```powershell
$env:FAKESMTP_API_TOKEN = 'fakesmtp_YOUR_API_TOKEN'
.\Export-FakeSmtpDiagnostics.ps1 -From '2026-12-20 10:00' -To '2026-12-20 13:00' -BaseUrl http://localhost:5000
```

The ZIP file contains a summary, a time line, the Windows event log, data of the computer and answers of the API.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The API part is missing | give `-BaseUrl` and a valid token |
| The System log is missing | start PowerShell as an administrator |
| The script stops because it found a name | nothing was written; report the kind of text to the project |

## Limitations

The event log and the data of the service exist only on Windows. After a restart the server log contains only the time since the start.

## Security

Addresses, names, IP addresses and secrets are replaced by labels; this cannot be switched off. The script only reads. Free text in a log can still contain something personal, so check the file.
