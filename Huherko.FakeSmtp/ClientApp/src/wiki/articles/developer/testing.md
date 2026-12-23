---
title: Testing
summary: Test suites, how to run them and what each one checks.
order: 60
admin: true
keywords: tests, xunit, pytest, playwright, k6, testy, testowanie
related: continuous-integration, build, extend
features: TEST.concurrency, TEST.race, TEST.chaos, TEST.soak_script, PERF.memory
---
| Suite | Command | Checks |
| --- | --- | --- |
| Program | `dotnet test Huherko.FakeSmtp.Tests` | logic, access rules, protocols, exports; with `E2E` also the running program and a browser |
| SMTP library | `dotnet test smtpserver/Rnwood.SmtpServer.Tests` | protocol |
| Panel logic and Wiki | `npm test` in `ClientApp` | functions without a browser, all articles of this Wiki |
| Black box | `python3 -m pytest` in `tools/qa` | the published program over SMTP, IMAP, POP3, HTTP and in Chromium |
| Installer scripts | `Invoke-Pester` in `deploy/windows/tests` | PowerShell |
| Load | `python3 tools/qa/perf/run_perf.py` | speed and memory; on a separate computer |

## Run the black-box tests

```bash
dotnet publish Huherko.FakeSmtp/Huherko.FakeSmtp.csproj -c Release -o out/app
python3 -m pip install -r tools/qa/requirements.txt
export FAKESMTP_APP=$PWD/out/app/Huherko.FakeSmtp.dll
cd tools/qa && python3 -m pytest -q
```

Every test starts its own server with a temporary data directory and free ports.

## Rules

- Mark a test with `@pytest.mark.covers("ID")`. The report shows functions without a test.
- A test that could not run is "skipped", never "passed".
- Do not remove a failing test. Find the reason.

## Not covered automatically

A real Microsoft tenant, real passkey devices, Microsoft Outlook and real phones. The articles of these functions say so.
