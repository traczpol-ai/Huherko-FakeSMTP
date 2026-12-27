"""Self-tests of tools/ci/runs.py: the results that the reports and the Quality Gate read (no network)."""
import re
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tools/ci"))
import runs  # noqa: E402


def run(id, name, created="2026-01-01T00:00:00Z"):
    return {"id": id, "name": name, "event": "push", "html_url": f"u{id}", "status": "completed", "conclusion": "success", "head_sha": "s", "created_at": created}


def job(name, conclusion="success"):
    return {"id": 1, "name": name, "html_url": "j", "status": "completed" if conclusion else "in_progress", "conclusion": conclusion}


def api(monkeypatch, all_runs, jobs):
    def gh(path):
        path = path.removeprefix("repos/o/r/actions/")
        if path.startswith("runs?"):
            return {"workflow_runs": all_runs}
        run_id = int(path.split("/")[1].partition("?")[0])
        return {"jobs": jobs[run_id]} if "/jobs" in path else next(r for r in all_runs if r["id"] == run_id)
    monkeypatch.setattr(runs, "gh", gh)
    monkeypatch.setattr(runs.time, "sleep", lambda _: None)


CI_JOBS = [job("security / dast (ZAP + API/SMTP tests on a local instance)"), job("security / codeql (csharp)", "failure"),
           job("Wiki / Articles against the code"), job("security-audit-round-3", "skipped"), job("Quality Gate", None)]


def test_jobs_of_ci_are_put_back_under_their_workflow(monkeypatch):
    api(monkeypatch, [run(1, "CI"), run(2, "Wiki")], {1: CI_JOBS, 2: []})
    result = runs.collect("o/r", "s", 1)
    assert set(result) == {"security", "Wiki", "CI"}          # a called workflow that was skipped has no results
    assert [j["name"] for j in result["security"]["jobs"]] == ["dast (ZAP + API/SMTP tests on a local instance)", "codeql (csharp)"]
    assert (result["security"]["conclusion"], result["Wiki"]["conclusion"], result["Wiki"]["run_id"]) == ("failure", "success", 1)


def test_outside_ci_the_latest_result_of_each_workflow_counts_and_the_own_run_wins(monkeypatch):
    all_runs = [run(3, "security", "2026-01-03T00:00:00Z"), run(1, "CI"), run(2, "Wiki", "2025-12-31T00:00:00Z")]
    api(monkeypatch, all_runs, {1: CI_JOBS, 2: [], 3: [job("semgrep")]})
    result = runs.collect("o/r", "s", 2)
    assert {k: v["run_id"] for k, v in result.items()} == {"security": 3, "Wiki": 2, "CI": 1}


@pytest.mark.parametrize("conclusions,expected", [(["success", "skipped"], ("completed", "success")), (["success", "failure", "cancelled"], ("completed", "failure")),
                                                  (["success", "cancelled"], ("completed", "cancelled")), (["skipped"], ("completed", "skipped")), (["failure", None], ("in_progress", None))])
def test_a_group_of_jobs_has_the_conclusion_of_a_run(conclusions, expected):
    assert runs.summary([job("x", c) for c in conclusions]) == expected


def test_a_workflow_without_a_run_is_not_found():
    rows = runs.siblings({"sha": "s", "runs": {}}, ["security"])["workflows"]
    assert rows == [{"workflow": "security", "run_id": None, "url": None, "event": None, "status": "not found", "conclusion": None}]


def test_the_download_takes_the_newest_artifact_of_each_pattern():
    sys.path.insert(0, str(ROOT / ".github/actions/download-artifact"))
    from download import choose
    artifacts = [{"id": 1, "name": "audit6-a"}, {"id": 2, "name": "audit6-a"}, {"id": 3, "name": "stage8-app"}, {"id": 4, "name": "wiki"}]
    assert [a["id"] for a in choose(artifacts, "", "audit6-* wiki")] == [2, 4]
    assert [a["id"] for a in choose(artifacts, "", "")] == [2, 3, 4]


def test_the_name_of_each_called_job_is_the_name_of_its_workflow():
    text = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
    called = re.findall(r"^    name: (.+)\n(?:    if: .+\n)?    uses: \./(.+)$", text, re.M)
    assert len(called) == text.count("uses: ./.github/workflows/") > 0
    for name, file in called:
        assert re.search(r"^name: (.+)$", (ROOT / file).read_text(encoding="utf-8"), re.M).group(1) == name
