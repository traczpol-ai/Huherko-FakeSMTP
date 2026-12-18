# Testing (stage 7)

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
