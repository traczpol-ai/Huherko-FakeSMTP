"""Self-tests of the stage 11 rules: a rule that cannot fail proves nothing."""
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import matrix  # noqa: E402
import category_report as report  # noqa: E402
import workflow_policy  # noqa: E402

SHA = "a" * 40
GOOD = f"""
on: [pull_request]
permissions:
  contents: read
jobs:
  x:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@{SHA}
        with:
          persist-credentials: false
      - run: echo ok
"""


def test_a_correct_workflow_has_no_problems():
    assert workflow_policy.check_workflow("x.yml", GOOD) == []


@pytest.mark.parametrize("old,new,expected", [
    (f"checkout@{SHA}", "checkout@v7", "not pinned"),
    ("permissions:\n  contents: read\n", "", "no top-level permissions"),
    ("contents: read", "contents: write", "write permission"),
    ("[pull_request]", "[pull_request_target]", "pull_request_target"),
    ("persist-credentials: false", "fetch-depth: 0", "keeps the token"),
    ("persist-credentials: false", "persist-credentials: true", "keeps the token"),
    ("echo ok", "echo ${{ github.event.pull_request.title }}", "event text"),
    ("echo ok", "echo ${{ github.head_ref }}", "event text"),
    ("echo ok", "echo ${{ secrets.DEPLOY_KEY }}", "secret DEPLOY_KEY"),
    ("echo ok", "python3 check.py | tee out.txt", "without pipefail"),
    ("on: [pull_request]", "on: [pull_request, workflow_call]", "runs twice"),
    ("on: [pull_request]", "on: [push, workflow_call]", "runs twice"),
    ("on: [pull_request]", "on: {workflow_call: , push: {branches: [master]}}", "runs twice"),
])
def test_each_rule_finds_its_violation(old, new, expected):
    assert old in GOOD
    problems = workflow_policy.check_workflow("x.yml", GOOD.replace(old, new))
    assert any(expected in p for p in problems), problems


@pytest.mark.parametrize("extra,found", [("", False), ("          path: previous\n", True)])
def test_a_local_action_needs_a_checkout_of_this_repository(extra, found):
    text = GOOD.replace("persist-credentials: false\n", "persist-credentials: false\n" + extra).rstrip() + "\n      - uses: ./.github/actions/example\n"
    assert any("before this repository is checked out" in p for p in workflow_policy.check_workflow("x.yml", text)) == found


def test_a_called_workflow_may_start_for_a_tag_and_must_not_use_secrets():
    called = GOOD.replace("on: [pull_request]", "on: {workflow_call: , push: {tags: ['v*']}, schedule: [{cron: '0 1 * * *'}]}")
    assert workflow_policy.check_workflow("x.yml", called) == []
    assert any("secret DEPLOY_KEY" in p for p in workflow_policy.check_workflow("x.yml", called.replace("echo ok", "echo ${{ secrets.DEPLOY_KEY }}")))


def test_a_test_file_that_no_workflow_starts_is_found():
    problems, _ = workflow_policy.check_tests("")
    assert any("test_api_sweep.py is started by no workflow" in p for p in problems)


def all_runs(**changes):
    runs = {}
    names = {"^unit-extra": "unit-extra (x)", "^Integration tests": "Integration tests (x)", "^Build win-x64": "Build win-x64 (x)", "^Instalacja uslugi": "Instalacja uslugi (x)",
             "^Test MSI": "Test MSI (x)", "^Panel forms": "Panel forms (x)", "^functional-ui": "functional-ui (x)", "^dast": "dast (x)", "^container": "container (x)"}
    for _, jobs in report.CATEGORIES:
        for workflow, pattern in jobs:
            name = names.get(pattern, pattern.strip("^$").replace("\\", ""))
            jobs_of_run = runs.setdefault(workflow, {"status": "completed", "url": "u", "jobs": []})["jobs"]
            if name not in [j["name"] for j in jobs_of_run]:
                jobs_of_run.append({"name": name, "status": "completed", "conclusion": changes.get(name, "success"), "url": "u"})
    return runs


def verdicts(runs):
    return {r["category"]: r["verdict"] for r in report.evaluate(runs)}


def test_all_jobs_green_is_a_pass():
    assert set(verdicts(all_runs()).values()) == {"PASS"}


@pytest.mark.parametrize("conclusion,verdict", [("failure", "FAIL"), ("timed_out", "FAIL"), ("skipped", "NOT PROVEN"), ("cancelled", "NOT PROVEN"), (None, "NOT PROVEN")])
def test_a_job_that_did_not_succeed_is_never_a_pass(conclusion, verdict):
    assert verdicts(all_runs(secrets=conclusion))["Secret scanning (Gitleaks)"] == verdict


def test_a_missing_job_or_workflow_is_never_a_pass():
    runs = all_runs()
    runs["security"]["jobs"] = [j for j in runs["security"]["jobs"] if j["name"] != "secrets"]
    assert verdicts(runs)["Secret scanning (Gitleaks)"] == "NOT PROVEN"
    assert set(verdicts({}).values()) == {"NOT PROVEN"}


def test_the_matrix_reads_what_a_test_looks_at():
    assert matrix.kinds_of("test_store", "assert stored") == {"positive"}
    assert "negative" in matrix.kinds_of("test_store", "assert r.status_code == 404")
    assert matrix.kinds_of("test_wrong_password_is_refused", "S11-001") == {"negative", "regression"}


def test_pester_tests_are_read_with_their_kinds(tmp_path):
    file = tmp_path / "Sample.Tests.ps1"
    file.write_text("""Describe 'x' {
    It 'tworzy plik' {
        $x | Should -Be 1
    }
    It 'odrzuca pustą listę' -ForEach @(1, 2) {
        { Test-It '' } | Should -Throw
    }
}
""", encoding="utf-8")
    kinds = {t["id"].partition("::")[2]: t["kinds"] for t in matrix.pester_tests(file)}
    assert kinds == {"tworzy plik": {"positive"}, "odrzuca pustą listę": {"negative", "boundary"}}


def test_windows_features_have_real_test_files():
    found = matrix.windows_tests()
    assert set(found) == set(matrix.WINDOWS) and all(found.values())


def test_only_checks_that_need_somebody_elses_product_are_accepted_as_gaps():
    import json
    accepted = json.loads((Path(matrix.__file__).parent / "accepted-gaps.json").read_text(encoding="utf-8"))
    assert set(accepted) == {"AUTH.entra_live_signin", "EXPORT.outlook_open"}
