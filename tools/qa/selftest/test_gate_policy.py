"""Self-tests of the quality gate decision logic (no server, no network): the gate must block on every condition of
stage 10 section 7 and must not block on a heavy scheduled suite."""
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from quality_gate import evaluate  # noqa: E402

POLICY = json.loads((Path(__file__).resolve().parents[1] / "gate-policy.json").read_text())


def good_runs(tier="pull_request"):
    runs = {}
    for wf, req in POLICY["tiers"][tier]["workflows"].items():
        names = [p.strip("^$").replace("\\(", "(").replace("\\", "") for p in req["jobs"]]
        runs[wf] = {"status": "completed", "conclusion": "success", "url": "u", "run_id": 1,
                    "jobs": [{"name": n, "status": "completed", "conclusion": "success"} for n in names]}
    return runs


def test_all_green_passes():
    assert evaluate(POLICY, "pull_request", good_runs())[0] == "PASS"
    assert evaluate(POLICY, "push", good_runs("push"))[0] == "PASS"


def test_failed_required_job_blocks():
    r = good_runs(); r["QA - functional tests"]["jobs"][1]["conclusion"] = "failure"
    v, f, _ = evaluate(POLICY, "pull_request", r)
    assert v == "BLOCK" and any(x["result"] == "BLOCK" for x in f)


def test_critical_e2e_failure_blocks():
    r = good_runs(); next(j for j in r["QA - functional tests"]["jobs"] if j["name"] == "QA ui")["conclusion"] = "failure"
    assert evaluate(POLICY, "pull_request", r)[0] == "BLOCK"


def test_required_suite_not_executed_blocks():
    r = good_runs(); del r["security"]
    v, f, _ = evaluate(POLICY, "pull_request", r)
    assert v == "BLOCK" and any(x["result"] == "MISSING" and x["workflow"] == "security" for x in f)


def test_skipped_required_job_is_not_a_pass():
    r = good_runs(); next(j for j in r["QA - functional tests"]["jobs"] if j["name"] == "QA smtp")["conclusion"] = "skipped"
    assert evaluate(POLICY, "pull_request", r)[0] == "BLOCK"


def test_missing_job_in_finished_run_blocks():
    r = good_runs(); r["QA - functional tests"]["jobs"] = [j for j in r["QA - functional tests"]["jobs"] if j["name"] != "QA api"]
    v, f, _ = evaluate(POLICY, "pull_request", r)
    assert v == "BLOCK" and any(x["result"] == "MISSING" for x in f)


def test_security_scanner_failure_blocks():
    r = good_runs(); next(j for j in r["security"]["jobs"] if j["name"].startswith("semgrep"))["conclusion"] = "failure"
    assert evaluate(POLICY, "pull_request", r)[0] == "BLOCK"


def test_unfinished_job_is_pending_not_pass():
    r = good_runs(); j = r["QA - functional tests"]["jobs"][2]; j["status"] = "in_progress"; j["conclusion"] = None
    assert evaluate(POLICY, "pull_request", r)[0] == "PENDING"


def test_reliability_failure_on_push_blocks_data_integrity():
    r = good_runs("push"); next(j for j in r["QA - reliability tests"]["jobs"] if j["name"].startswith("concurrency"))["conclusion"] = "failure"
    assert evaluate(POLICY, "push", r)[0] == "BLOCK"


def test_heavy_scheduled_suites_never_block_a_pull_request():
    r = good_runs()                               # performance, mutation, weekly, docker are not in the policy tiers at all
    for name in POLICY["scheduled_not_blocking"]:
        assert name not in POLICY["tiers"]["pull_request"]["workflows"] and name not in POLICY["tiers"]["push"]["workflows"]
    assert evaluate(POLICY, "pull_request", r)[0] == "PASS"


def test_optional_reliability_failure_on_pr_blocks_but_absence_does_not():
    r = good_runs()
    assert evaluate(POLICY, "pull_request", r)[0] == "PASS"
    r["QA - reliability tests"] = {"status": "completed", "conclusion": "failure", "url": "u", "run_id": 2, "jobs": []}
    assert evaluate(POLICY, "pull_request", r)[0] == "BLOCK"
