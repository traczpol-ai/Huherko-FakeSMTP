# Testing (stages 7 and 9)

Huherko FakeSMTP is tested on four layers. All of them run against the code in this repository; none touches production.

| Layer | Where | What | CI |
|---|---|---|---|
| Unit and service tests | `Huherko.FakeSmtp.Tests`, `smtpserver/Rnwood.SmtpServer.Tests` (xUnit) | logic, ACL, migrations, protocols, export formats | `fork - Windows package` (unit-tests job) |
| Process-based integration | `Huherko.FakeSmtp.Tests/E2E` (xUnit) | the real application process over SMTP, IMAP, POP3, HTTP | `QA - functional tests` (xunit-integration) |
| Black-box QA suite | `tools/qa` (pytest) | API, SMTP, IMAP/POP3, relay, export, recovery, regression, web panel in Chromium | `QA - functional tests` (qa matrix: api, smtp, ui, regression-recovery) |
| Performance | `tools/qa/perf` (k6 + SMTP load generator) | normal, peak, SMTP stress, spike, soak, recovery, scaling | `QA - performance tests`, manual or weekly, dedicated runner |

## Running the black-box suite locally

```bash
python3 -m pip install -r tools/qa/requirements.txt
python3 -m playwright install chromium           # only for tests/test_ui.py
dotnet publish Huherko.FakeSmtp/Huherko.FakeSmtp.csproj -c Release -o out/app
export FAKESMTP_APP=$PWD/out/app/Huherko.FakeSmtp.dll
cd tools/qa && python3 -m pytest -q               # all layers, about 10 minutes
```

Every test starts its own application process in a temporary directory with free ports. Nothing is shared, nothing is
left behind.

Each test carries `@pytest.mark.covers(...)` with the feature or API operation ids it exercises. `tools/qa/report.py`
joins those ids with the OpenAPI document (`tools/qa/inventory/openapi.json`), the feature inventory
(`tools/qa/features.py`) and the xUnit results into the coverage matrix. An item without a test is reported as
`NOT TESTED`; an item covered only by the contract sweep is `PARTIAL`. When you add an endpoint or a feature, add it to
the inventory (endpoints appear automatically after `openapi.json` is regenerated) and tag the tests that cover it.

```bash
python3 tools/qa/report.py --pytest tools/qa/results.json --unit out/test-results/unit.trx --perf out/perf-results.json --out out/report
```

## Performance tests

```bash
python3 tools/qa/perf/run_perf.py --phases normal,peak,smtp,spike,recovery,scale            # about 15 minutes
python3 tools/qa/perf/run_perf.py --phases soak --soak-minutes 60                            # soak
```

`run_perf.py` starts its own isolated instance (`--maxconnectionsperclient=0` so that 100 simultaneous SMTP
connections from one load generator are possible; the default limit is 25 per client address and answers `421`),
seeds it, drives it with k6 and an SMTP load generator that accounts for every message by id (received, stored,
lost, duplicated) and samples CPU, memory, threads and sockets of the server process. Run it on a machine with a fixed
resource budget and without other work: the load generators share the host with the server.

## Stage 9: automation in GitHub Actions

Every change is checked by workflows; nothing needs to be started by hand.

| Trigger | Workflow and jobs |
|---|---|
| Pull request | `QA - functional tests`: build, process-based xUnit integration, QA api / smtp / ui (Chromium) / regression-recovery, then `Report and gate`. `fork - Windows package`: unit tests (xUnit and node:test), Pester, MSI. `security`: scanners (unchanged). |
| Push to master (and `claude/**`, `feature/**`) | the same plus UI in Firefox and WebKit, client compatibility on ubuntu-22.04, ubuntu-latest and windows-latest, unit tests with code coverage. `QA - reliability tests` (master only). |
| Daily | `QA - functional tests` 02:30 UTC (full tier), `QA - reliability tests` 03:45 UTC |
| Weekly / manual | `QA - mutation tests` (Stryker.NET), `QA - performance tests` on the dedicated `perf` runner: normal, peak, SMTP stress, spike, soak (60 min), recovery, volume (10,000 or 100,000 messages), heavy reliability (resource exhaustion) |

### Reliability tests (`tools/qa/tests/test_reliability.py`)

Each test starts its own application process in a temporary directory; destructive actions only touch that instance.

| Area | What is checked, pass criterion |
|---|---|
| Concurrency | 25 parallel SMTP sessions: every accepted subject stored exactly once; 6 readers + 4 deleters in parallel: no 5xx; parallel token creation: distinct working tokens |
| Race conditions | same message deleted by 12 clients: no 5xx, message gone; same user created by 10 clients: exactly one 201; mark read racing delete: no 5xx |
| Data integrity | 40 messages with random attachments: SHA-256 of every attachment equals what was sent, Polish text intact; after load and `kill -9` the SQLite file passes `integrity_check`/`foreign_key_check` and every acknowledged message is present; API count equals database count |
| Backup and restore | cold copy of the data directory restored after deleting everything; `sqlite3` online backup during receiving is complete and consistent |
| Migration | removing the newest migration (index and history row) is re-applied on start with data kept; migrating twice is idempotent |
| Upgrade and rollback | damaged database then restore of the pre-upgrade copy restores service; a database from a newer release is refused with the documented message and left untouched |
| Resource exhaustion | 200 idle SMTP connections: server and HTTP stay responsive and recover; oversize message rejected, small one stored; 3000 recipients and a 2 MB header line do not crash the server; RSS growth below 400 MB for 60 MB of mail |
| Volume | 10,000 messages (`QA_VOLUME=100000` on the dedicated runner): none lost or duplicated, list/sort/search under their limits, survive restart |
| Compatibility | curl and smtplib (HELO, EHLO, 8BITMIME) clients; UI in Chromium, Firefox, WebKit |

### Gate and report

`tools/qa/gate.py` merges the result files and fails the run when a required layer executed fewer tests than its
minimum (the suite did not run), when any test failed, or when a required job did not succeed. SKIPPED and INCOMPLETE
tests are listed as such and never counted as PASS. `tools/qa/report.py` then writes `functional-tests.{html,json,md}`,
`test-coverage.csv` and `performance-results.json` (artifact `functional-test-report`), including the Actions run id,
code coverage (`coverage_summary.py`), the number of prepared and executed tests and the time per layer.

### Mutation tests

`Huherko.FakeSmtp.Tests/stryker-config.json` mutates the access-control normalisers and expression core and runs the
`Acl` unit tests against every mutant. Break threshold: see the file. Run locally with
`SkipClientApp=true dotnet tool run dotnet-stryker -f stryker-config.json` from `Huherko.FakeSmtp.Tests`.

### Failing test procedure

1. Download the artifact of the failed job (logs, JSON, screenshots). 2. Reproduce locally with the commands above.
3. Find the cause, fix it on a branch and add a regression test next to the failing one. 4. Never change the expected
result to make a test pass and never delete a test that reports a real defect.
