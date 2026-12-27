"""Self-tests of the quality gate decision logic (no server, no network): the gate must block on every condition of
stage 10 section 7 and must not block on a heavy scheduled suite."""
import json
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from quality_gate import evaluate  # noqa: E402

POLICY = json.loads((Path(__file__).resolve().parents[1] / "gate-policy.json").read_text())


def good_runs():
    runs = {}
    for wf, req in POLICY["required"].items():
        names = [p.strip("^$").replace("\\(", "(").replace("\\", "") for p in req["jobs"]]
        runs[wf] = {"status": "completed", "conclusion": "success", "url": "u", "run_id": 1,
                    "jobs": [{"name": n, "status": "completed", "conclusion": "success"} for n in names]}
    return runs


def job(runs, workflow, start):
    return next(j for j in runs[workflow]["jobs"] if j["name"].startswith(start))


def test_all_green_passes():
    assert evaluate(POLICY, good_runs())[0] == "PASS"


@pytest.mark.parametrize("workflow,name", [("QA - functional tests", "Integration tests"), ("QA - functional tests", "QA ui"), ("QA - functional tests", "UI webkit"),
                                           ("security", "semgrep"), ("QA - reliability tests", "concurrency"), ("CI", "Audit reports")])
@pytest.mark.parametrize("conclusion", ["failure", "cancelled", "skipped", "timed_out", None])
def test_a_required_job_without_success_blocks(workflow, name, conclusion):
    r = good_runs(); job(r, workflow, name)["conclusion"] = conclusion
    v, f = evaluate(POLICY, r)
    assert v == "BLOCK" and any(x["result"] == "BLOCK" and x["workflow"] == workflow for x in f)


def test_required_suite_not_executed_blocks():
    r = good_runs(); del r["security"]
    v, f = evaluate(POLICY, r)
    assert v == "BLOCK" and any(x["result"] == "MISSING" and x["workflow"] == "security" for x in f)


def test_missing_job_in_finished_run_blocks():
    r = good_runs(); r["QA - functional tests"]["jobs"] = [j for j in r["QA - functional tests"]["jobs"] if j["name"] != "QA api"]
    v, f = evaluate(POLICY, r)
    assert v == "BLOCK" and any(x["result"] == "MISSING" for x in f)


@pytest.mark.parametrize("conclusion,verdict", [("failure", "BLOCK"), ("cancelled", "BLOCK"), ("skipped", "PASS"), (None, "PASS")])
def test_a_job_outside_the_list_blocks_only_when_it_failed(conclusion, verdict):
    r = good_runs()      # None: the gate itself is still running
    r["security-audit-round-5"] = {"status": "completed", "conclusion": conclusion, "url": "u", "run_id": 2,
                                   "jobs": [{"name": "tls-mail", "status": "completed", "conclusion": conclusion}]}
    assert evaluate(POLICY, r)[0] == verdict


def test_heavy_scheduled_suites_never_block_a_pull_request():
    assert not set(POLICY["scheduled_not_blocking"]) & set(POLICY["required"])
