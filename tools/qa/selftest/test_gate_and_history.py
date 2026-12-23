"""Self-tests of gate.py and history.py: a run without results must fail, results in a subfolder must be found."""
import json
import subprocess
import sys
from pathlib import Path

QA = Path(__file__).resolve().parents[1]


def gate(folder, *require):
    return subprocess.run([sys.executable, str(QA / "gate.py"), "--out", str(folder / "merged.json"),
                           "--results", str(folder / "results/qa-quality-results-*/**/qa-quality-*.json"), "--require", *require],
                          capture_output=True, text=True)


def test_missing_results_block(tmp_path):
    r = gate(tmp_path, "contract:1")
    assert r.returncode == 1 and "executed 0 tests" in r.stdout


def test_results_are_found_at_the_top_and_in_a_subfolder(tmp_path):
    for i, sub in enumerate(("", "out")):       # upload-artifact keeps the folder when a step uploads more than one path
        d = tmp_path / f"results/qa-quality-results-{i}" / sub
        d.mkdir(parents=True)
        (d / f"qa-quality-{i}.json").write_text(json.dumps([{"id": f"t{i}", "layer": "contract", "status": "PASS", "detail": ""}]))
    r = gate(tmp_path, "contract:2")
    assert r.returncode == 0, r.stdout


def test_history_starts_from_the_empty_file_of_a_new_branch(tmp_path):
    (tmp_path / "h.json").write_text("")
    (tmp_path / "r.json").write_text(json.dumps([{"id": "a", "source": "x", "status": "PASS"}]))
    r = subprocess.run([sys.executable, str(QA / "history.py"), "add-tests", "--history", str(tmp_path / "h.json"), "--results", str(tmp_path / "r.json"),
                        "--run-id", "1", "--sha", "s", "--event", "push"], capture_output=True, text=True)
    assert r.returncode == 0, r.stderr
    assert len(json.loads((tmp_path / "h.json").read_text())["runs"]) == 1
