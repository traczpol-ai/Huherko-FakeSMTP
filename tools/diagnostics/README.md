# Anonymised diagnostics export

Collects anonymised diagnostics of a Huherko FakeSMTP instance for a time range into one ZIP (Event Log, service and process
start times, API diagnostics, server log, soak samples). Built to find out what happened to the server at about minute 1190 of a soak.

## Files (keep them together)

- `Export-FakeSmtpDiagnostics.ps1` is the script you run.
- `FakeSmtpDiagnostics.psm1` is its helper module. **It must be in the same folder as the .ps1.** Copying only the .ps1 fails.

## Run (Windows, PowerShell 7.4+, on the computer that runs the server)

Unpack the whole folder, for example to `C:\Diag`, then:

```powershell
cd C:\Diag
Unblock-File .\*.ps1, .\*.psm1                      # only if Windows blocks files from a download
$env:FAKESMTP_API_TOKEN = '<administrator API token>'   # panel: Account > API tokens
.\Export-FakeSmtpDiagnostics.ps1 -From '2026-12-20 10:00' -To '2026-12-20 13:00' `
    -BaseUrl http://localhost:5000 `
    -SoakSamples D:\soak\soak-samples.csv -SoakResults D:\soak\soak-results.json
```

Preview without reading or writing anything: add `-WhatIf`. The result is `.\diagnostics-out\fakesmtp-diagnostics-<time>.zip`.
Start PowerShell as administrator to include the System log. Without `-BaseUrl` the API part is skipped.
Times are local to the computer: for a soak that started 2026-12-19 15:33, minute 1190 is about 11:23 on 2026-12-20.

Names, addresses, tokens and message subjects are replaced by consistent pseudonyms. Read `summary.md` inside the ZIP once before sending it.
Full description: `docs/diagnostics-export.md` in the repository.
