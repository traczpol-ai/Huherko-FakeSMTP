# Soak test on your own instance (PowerShell)

`tools/qa/soak/Invoke-FakeSmtpSoak.ps1` runs a long soak test (for example 12 or 24 hours) against a Huherko FakeSMTP instance
that you run yourself, on Windows or Linux. It needs only **PowerShell 7** (`pwsh`); no Python and no k6.

For the chosen time it
- sends mail to the SMTP port at a steady rate (raw SMTP, so it behaves like any client),
- reads through the REST API at a steady rate (message list and message details), recording p50/p95/p99 latency,
- samples the server process on the same computer (CPU, memory, threads, handles), once per minute by default,
- at the end checks that **every message the server acknowledged is stored exactly once** (no loss, no duplicates).

It only adds mail whose subject starts with `SOAK <run id>`. It never deletes anything.

## Before you start

1. Install PowerShell 7.4 or later (already required by the installer scripts). Check with `pwsh -v`.
2. Create an API token: sign in to the panel, **Account > API tokens**, create a token that is valid for longer than the run.
3. Know the SMTP port (Settings > Listeners; default 25) and the panel address (for example `http://localhost:5000` or `https://localhost:5443`).
4. Size the mailbox. 12 hours at 1 message per second is 43,200 messages of about 4 KB each, roughly 200 MB of database.
   Check **Settings > Messages to keep** (the retention limit): if it is lower than the number of messages the run will send,
   retention removes old messages during the run and the final check reports them as missing. Raise it for the run or lower the rate.
5. The default API limit is 1,200 requests per minute per account (20 per second). The default read rate of the script (5 per second) is well below it.

## Run it

```powershell
$env:FAKESMTP_API_TOKEN = '<token>'
# Trial, about 3 minutes
.\tools\qa\soak\Invoke-FakeSmtpSoak.ps1 -BaseUrl http://localhost:5000 -SmtpPort 25 -DurationHours 0.05
# 12 hours
.\tools\qa\soak\Invoke-FakeSmtpSoak.ps1 -BaseUrl http://localhost:5000 -SmtpPort 25 -DurationHours 12 -MessagesPerSecond 1 -OutDir D:\soak
# 24 hours, self-signed HTTPS panel
.\tools\qa\soak\Invoke-FakeSmtpSoak.ps1 -BaseUrl https://localhost:5443 -SkipCertificateCheck -DurationHours 24
```

| Parameter | Default | Meaning |
|---|---|---|
| `-BaseUrl` | required | panel address |
| `-ApiToken` | `$env:FAKESMTP_API_TOKEN` | API token |
| `-SmtpHost`, `-SmtpPort` | localhost, 25 | SMTP listener |
| `-DurationHours` | 12 | run time |
| `-MessagesPerSecond` | 1 | send rate |
| `-ApiRequestsPerSecond` | 5 | read rate |
| `-MessageSizeKb` | 4 | message size |
| `-ProcessName` | `Huherko.FakeSmtp` | process on this computer to sample (`''` for a remote instance) |
| `-SampleSeconds` | 60 | sampling interval |
| `-MaxApiFailurePercent` | 0.5 | allowed API read failures |
| `-OutDir` | `.\soak-out` | where results go |
| `-NoVerifyAll` | off | count only; skip the page-by-page duplicate check |
| `-IncludeHostDetails` | off | write real address and computer name into the result files (default: anonymised) |

If the instance runs as a Windows service the process is `Huherko.FakeSmtp` (check Task Manager, Details). Run the script in a
session that stays open (a scheduled task or `Start-Process pwsh -ArgumentList ...`) and keep the computer from sleeping.

## Results are saved to files (anonymised)

The script writes its results to files, so you can analyse them afterwards (Excel, Power BI, a script). They are written to the
directory given with `-OutDir`; without it, to a folder named `soak-out` inside the directory you ran the script from. The
folder is created if it does not exist. The files are anonymised (see below).

| File | Content | When |
|---|---|---|
| `soak-samples.csv` | one row per sample (every `-SampleSeconds`): time, minutes since start, messages sent / acknowledged / failed / refused, API requests ok / failed, API p50 / p95 / p99 in ms, CPU %, memory MB, threads, handles | written during the run, so an interrupted run still leaves data |
| `soak-results.json` | the verdict and the summary (counts, stored vs acknowledged, missing, duplicates, API failure percent, latency percentiles, memory growth, problems found) plus all samples | at the end, also after Ctrl+C |
| `soak-summary.txt` | the same summary as plain text | at the end |

The exit code is `0` for PASS, `1` for FAIL (with the reasons in `problems`) and `2` when the run could not start.

The verdict is FAIL when an acknowledged message is not stored, a message is stored twice, an SMTP send failed, API failures exceed
`-MaxApiFailurePercent`, or the run was interrupted. Memory growth is reported (`rssGrowthPercentFirstToLastTenth`) but is a
finding for you to judge, not an automatic failure: compare the first and the last hours in the CSV.

## What is anonymised (by default)

The output of the script is safe to paste into a ticket or send to someone else. By default neither the console output nor the
result files contain: the address of the instance or of the SMTP listener (replaced by a short label such as `instance-1a2b3c4d`),
the name of the computer (`machine-...`), user names, the API token, e-mail addresses or message contents, IP addresses, host
names, URLs and file paths (error texts are cleaned of them, and unexpected errors print a short cleaned message without the
script path). What remains is the run id, counts, timings, the verdict and process figures (CPU, memory, threads, handles).
Pass `-IncludeHostDetails` only if you need the real address and computer name in the files, for example for your own records.
CI checks this on every pull request (`tests/test_soak_script.py`): the result files, the console output and the error output
are scanned for addresses, host names, tokens and paths.

## Notes

- Do not compare numbers between different computers; compare runs on the same computer.
- Do not run it against an instance whose mail you need; it adds messages. A copy of the data directory is a good test target.
- The script is checked in CI with a short run (`tests/test_soak_script.py`, job `soak-script`), not with a 12 hour run.
