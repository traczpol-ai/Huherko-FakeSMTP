# Testing (stages 7 and 9)

Huherko FakeSMTP is tested on four layers. All of them run against the code in this repository; none touches production.

| Layer | Where | What | CI |
|---|---|---|---|
| Unit and service tests | `Huherko.FakeSmtp.Tests`, `smtpserver/Rnwood.SmtpServer.Tests` (xUnit) | logic, ACL, migrations, protocols, export formats | `fork - Windows package` (unit-tests job) |
| Process-based integration | `Huherko.FakeSmtp.Tests/E2E` (xUnit) | the real application process over SMTP, IMAP, POP3, HTTP | `QA - functional tests` (xunit-integration) |
| Panel forms (xUnit, Chromium) | `Huherko.FakeSmtp.Tests/E2E/WebUI` (Playwright for .NET) | access rules, users, API tokens, listeners, TLS, branding, relay rules, import, search | `QA - functional tests` (xunit-webui, job `Panel forms (xUnit, Chromium)`), required by the Quality Gate |
| Black-box QA suite | `tools/qa` (pytest) | API, SMTP, IMAP/POP3, relay, export, recovery, regression, web panel in Chromium | `QA - functional tests` (qa matrix: api, smtp, ui, regression-recovery) |
| Performance | `tools/qa/perf` (k6 + SMTP load generator) | normal, peak, SMTP stress, spike, soak, recovery, scaling | `QA - performance tests`, manual, dedicated runner |

## Running the black-box suite locally

```bash
python3 -m pip install -r tools/qa/requirements.txt
python3 -m playwright install chromium           # only for tests/test_ui*.py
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

Every change is checked by workflows; nothing needs to be started by hand. All of it is one run of the workflow `CI`
(`.github/workflows/ci.yml`):

- Every suite runs once per change. The called workflows have no `pull_request` or `push` trigger of their own; the job
  `policy` refuses one.
- A branch without a pull request is not tested. Open a draft pull request, or start `CI` by hand on the branch.
- `Audit reports` and `Quality Gate` need the results of the other workflows. They start when those have ended, so no
  runner is held only to wait. **Re-run failed jobs** runs them again as well.
- A new commit in the same pull request cancels the run of the previous one.

| Trigger | Workflow and jobs |
|---|---|
| Pull request, push to master | `CI` calls the other workflows: `QA - functional tests` (process-based xUnit integration, api / smtp / ui / regression-recovery, UI in Firefox and WebKit, client compatibility on ubuntu-22.04, ubuntu-latest and windows-latest, code coverage), `QA - quality tests`, `QA - reliability tests`, `fork - Windows package` (unit tests, Pester, MSI), `security`, the audit workflows and `Wiki`. Then `Audit reports` and `Quality Gate`. |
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

## Stage 10: quality assurance and continuous testing

One local command runs everything that can run on a developer machine and lists what it could not run:

```
tools/qa/run-all.sh --out /tmp/qa-all      # unit, QA suite (api, smtp, ui, reliability, chaos, property, ...), stage 8, gate, report
python3 tools/qa/quality_report.py ...     # quality-report.{html,md,json}, test-coverage-matrix.csv, security-summary.md
```

New suites in `tools/qa/tests`: `test_contract.py` (frontend calls and TypeScript models against OpenAPI),
`test_property_differential.py` (Hypothesis; MimeKit against Python `email`), `test_protocol_conformance.py` (SMTP/MIME RFCs
over raw sockets), `test_idempotency.py`, `test_configuration_observability.py`, `test_chaos.py` (kill -9, SIGSTOP, floods,
garbage; counts accepted, stored, lost and duplicated messages). `tools/qa/docker/test_docker.py` needs `QA_IMAGE` and runs
in `qa-docker.yml` only. `repro_build.py` builds twice and compares SHA-256 of every file. `QA_SHUFFLE_SEED` shuffles test order.

Mutation testing: `tools/qa/mutation/run_mutants.py` applies the 10 mutants of `mutants.json` to the source, runs the
selected tests and restores the source (`--min-score`). `flaky.py` repeats tests and classifies flaky / order-dependent
ones; `history.py` keeps results on the `qa-history` branch and compares performance only between comparable environments.

| Workflow | Trigger | Content |
|---|---|---|
| `ci` | PR, push to master, manual | calls the workflows marked with `ci`, then writes the audit reports and the check "Quality Gate" from `tools/qa/gate-policy.json` |
| `qa-functional` | `ci`, daily | build, unit, API, SMTP, UI, E2E, security-relevant suites |
| `qa-quality` | `ci`, daily | contract, conformance, idempotency, configuration, property/differential, gate self-tests, reproducible build, light load (daily) |
| `audit-stage11` | `ci`, weekly | rules for workflows and tests, coverage matrix with positive, negative and boundary tests, sanitiser fuzzing in Chromium, desktop start, one table of all test categories |
| `qa-docker` | PR (docker paths), push | fresh install, configuration, recovery in a container |
| `qa-reliability` | `ci`, daily | reliability, recovery, chaos |
| `qa-weekly` | weekly, manual | flaky detection, long chaos, 1000-example property run |
| `qa-mutation` | weekly, manual | mutation score (minimum 80) |
| `qa-campaign` | manual | full campaign on the isolated `perf` runner (see [perf-runner.md](perf-runner.md)) |

Heavy load, soak, volume and 12-24 h runs never run on shared runners. A long soak can be run on your own instance with [soak-test.md](soak-test.md) (PowerShell 7 only). Not run in this repository: the isolated runner
(it does not exist), Windows MSI/service, real Entra, WebAuthn, Outlook opening of PST/MSG. Proposed branch protection:
[branch-protection.md](branch-protection.md) (not applied).

## Panel forms

The API tests send JSON directly, so a form that builds a wrong request stays invisible to them (the relay rules form of
1.0.22 dropped its `expression` field). Forms are therefore tested by typing into the real panel and reading the result
back through the API:

- `tools/qa/tests/test_ui_forms.py`: user groups, Entra tenants (no real tenant), compose and send, mail folders and
  mail rules, import and share, the export wizard through all six steps to a downloaded CSV and XLSX, and the log, session,
  audit and API browser screens.
- `tools/qa/tests/test_ui_relay_rules.py`: the relay rules form with four spellings of the expression.
- `Huherko.FakeSmtp.Tests/E2E/WebUI`: the older xUnit browser tests. They were filtered out of every workflow until
  December 2026 and had drifted (four tests failed on English UI text and the old relay form); they run again in the
  `Panel forms (xUnit, Chromium)` job. Locally: `PLAYWRIGHT_BROWSERS_PATH=... dotnet test --filter "FullyQualifiedName~E2E.WebUI"`.

Not testable in CI and reported as `NOT TESTED` in the matrix on purpose: passkeys in a browser (needs an authenticator),
Entra sign-in against a real tenant, PST/MSG opened in Outlook, the Windows service and MSI on a real server.
