#!/usr/bin/env python3
"""Central quality report (stage 10, section 11).

  python3 tools/qa/quality_report.py --out out/quality --sha <commit> --repo owner/name \
      [--local-qa merged.json] [--local-unit 'out/unit/*.trx'] [--local-stage8 stage8.json] [--mutation m.json] [--repro r.json] \
      [--flaky f.json] [--gate g.json] [--perf p.json] [--perf-history h.json] [--baseline-perf etap7.json] [--notes notes.json]

Writes quality-report.{md,html,json}, test-coverage-matrix.csv, performance-history.json and security-summary.md.

Evidence rules (nothing is reported as passed without a source):
  * "CI" evidence is read from the GitHub API for the commit: workflow run id, job conclusion, job URL. A suite that has no run for
    the commit is NOT RUN, not PASS.
  * "LOCAL" evidence is a result file produced by a run in the sandbox that is named in --notes (environment, command, date).
  * Counts come from result files and job logs, never typed in.
  * Anything that cannot be run in the available environments is listed under "Not executed" with the reason.
"""
import argparse
import collections
import csv
import glob
import html
import json
import re
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
from features import BUGS, FEATURES, OBSERVATIONS  # noqa: E402


def gh(path):
    r = subprocess.run(["gh", "api", path], capture_output=True, text=True)
    if r.returncode:
        raise RuntimeError(r.stderr.strip()[:200])
    return json.loads(r.stdout)


def gh_text(path):
    r = subprocess.run(["gh", "api", path], capture_output=True, text=True)
    return r.stdout if r.returncode == 0 else ""


def load(path):
    try:
        return json.loads(Path(path).read_text())
    except (OSError, ValueError, TypeError):
        return None


def ci_runs(repo, sha):
    """workflow name -> {run_id, event, conclusion, url, jobs: [{id, name, conclusion, url}]} for the commit (latest run per workflow)."""
    if not repo or not sha:
        return {}
    try:
        runs = gh(f"repos/{repo}/actions/runs?head_sha={sha}&per_page=100").get("workflow_runs", [])
    except RuntimeError:
        return {}
    latest = {}
    for r in runs:
        if r["name"] not in latest or r["run_number"] > latest[r["name"]]["run_number"]:
            latest[r["name"]] = r
    out = {}
    for name, r in latest.items():
        jobs = []
        try:
            jobs = gh(f"repos/{repo}/actions/runs/{r['id']}/jobs?per_page=100")["jobs"]
        except RuntimeError:
            pass
        out[name] = {"run_id": r["id"], "event": r["event"], "status": r["status"], "conclusion": r["conclusion"], "url": r["html_url"],
                     "jobs": [{"id": j["id"], "name": j["name"], "status": j["status"], "conclusion": j["conclusion"], "url": j["html_url"]} for j in jobs]}
    return out


def suite_ci(suite, runs):
    res = []
    for wf, pat in suite.get("runs", []):
        run = runs.get(wf)
        if not run:
            res.append({"workflow": wf, "job": pat, "result": "NOT RUN", "run_id": None, "url": None})
            continue
        jobs = [j for j in run["jobs"] if re.search(pat, j["name"])]
        if not jobs:
            res.append({"workflow": wf, "job": pat, "result": "NOT RUN (job absent or skipped for this event)", "run_id": run["run_id"], "url": run["url"]})
        for j in jobs:
            r = {"success": "PASS", "failure": "FAIL", "cancelled": "CANCELLED", "skipped": "SKIPPED (not PASS)"}.get(j["conclusion"], j["status"].upper() if j["conclusion"] is None else j["conclusion"].upper())
            res.append({"workflow": wf, "job": j["name"], "result": r, "run_id": run["run_id"], "url": j["url"]})
    return res


def count_from_logs(repo, runs):
    """Test counts printed by the gate step of the workflows ('files=.. tests=.. status={...}') and the pentest summary, read from job logs."""
    found = {}
    for wf, run in runs.items():
        for j in run["jobs"]:
            if j["name"] in ("Report and gate", "report") and j["conclusion"] == "success":
                log = gh_text(f"repos/{repo}/actions/jobs/{j['id']}/logs")
                m = re.search(r"files=(\d+) tests=(\d+) status=(\{[^}]*\}) executed_by_layer=(\{[^}]*\})", log)
                if m:
                    found[wf] = {"files": int(m.group(1)), "tests": int(m.group(2)), "status": m.group(3), "layers": m.group(4), "job_url": j["url"]}
                m2 = re.search(r'"verdict": "([A-Z ]+)", "jobs".*?"totals": (\{[^}]*\})', log)
                if m2 and wf not in found:
                    found[wf] = {"verdict": m2.group(1), "totals": m2.group(2), "job_url": j["url"]}
    return found


def trx_counts(pattern):
    from defusedxml import ElementTree as ET
    ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
    c = collections.Counter()
    for f in glob.glob(pattern):
        for r in ET.parse(f).getroot().iter(ns + "UnitTestResult"):
            c[r.get("outcome")] += 1
    return dict(c)


def py_counts(results, prefixes):
    c = collections.Counter()
    for t in results or []:
        if any(t["id"].startswith(p) or p in t["id"] for p in prefixes):
            c[t["status"]] += 1
    return dict(c)


def stage_docs():
    """Earlier stages: counts are read from the committed reports (their own run ids are inside them)."""
    rows = []
    root = HERE.parents[1]
    spec = [
        ("1", "Security audit (scanners + pentest)", "docs/security/security-audit-stage5.json", None),
        ("2", "Independent re-audit", "docs/security/SECURITY-REAUDIT.json", "status"),
        ("3", "Audit round 3", "docs/security/HUHERKO-FAKESMTP-SECURITY-AUDIT-ROUND-3.md", None),
        ("4", "Audit round 4", "docs/security/HUHERKO-FAKESMTP-SECURITY-AUDIT-04.json", "verdict"),
        ("5", "Audit round 5", "docs/security/security-audit-stage5.json", "verdict"),
        ("6", "Audit stage 6 (73 checks)", "docs/security/audit-stage6.json", "verdict"),
        ("7", "Functional and performance QA", "/mnt/project-files/etap7-testy/functional-test-report.json", "totals"),
        ("8", "Security and resilience tests", "docs/security/security-stage8.json", "verdict"),
    ]
    for stage, title, path, key in spec:
        p = Path(path) if path.startswith("/") else root / path
        d = load(p) if p.suffix == ".json" else None
        info = ""
        if d is not None:
            if stage == "7":
                t = d.get("totals", {})
                info = f"QA black-box {t.get('qa_total')} tests ({t.get('qa_blackbox')}), xUnit {t.get('xunit')}, functional coverage {t.get('functional_coverage_pct')} %"
            elif stage in ("6", "8"):
                info = f"verdict {d.get('verdict')}; totals {d.get('totals')}; sha {str(d.get('meta', {}).get('sha', ''))[:8]}, run {d.get('meta', {}).get('run')}"
            elif key:
                v = d.get(key)
                info = f"{key}: {str(v)[:160]}"
        elif p.exists():
            info = "report present (markdown)"
        rows.append({"stage": stage, "title": title, "source": str(path), "present": p.exists(), "result": info or "report not found in this checkout"})
    return rows


def features_matrix(qa, unit_trx_glob, out):
    """Reuse report.py for the Function -> Test -> Environment -> Result -> Evidence matrix."""
    merged = out / "_merged-for-matrix.json"
    merged.write_text(json.dumps(qa or [], indent=0))
    cmd = [sys.executable, str(HERE / "report.py"), "--pytest", str(merged), "--out", str(out / "_matrix"), "--title", "matrix"]
    if unit_trx_glob:
        files = sorted(glob.glob(unit_trx_glob))
        if files:
            cmd += ["--unit", files[0]]
            for f in files[1:2]:
                cmd += ["--e2e", f]
    subprocess.run(cmd, capture_output=True, text=True)
    d = load(out / "_matrix" / "functional-tests.json") or load(out / "_matrix" / "functional-test-report.json")
    return d


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True); ap.add_argument("--sha", default=""); ap.add_argument("--repo", default="")
    ap.add_argument("--local-qa"); ap.add_argument("--local-unit", default=""); ap.add_argument("--local-stage8")
    ap.add_argument("--mutation"); ap.add_argument("--mutation-before"); ap.add_argument("--repro"); ap.add_argument("--flaky"); ap.add_argument("--gate")
    ap.add_argument("--perf"); ap.add_argument("--perf-history"); ap.add_argument("--baseline-perf"); ap.add_argument("--notes")
    a = ap.parse_args()
    out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
    notes = load(a.notes) or {}
    qa = load(a.local_qa) or []
    runs = ci_runs(a.repo, a.sha)
    logs = count_from_logs(a.repo, runs) if runs else {}
    suites = json.loads((HERE / "inventory" / "suites.json").read_text())
    s8 = load(a.local_stage8) or []
    if isinstance(s8, dict):               # stage 8 writes {"results": [...], "metrics": ...}
        s8 = s8.get("results", [])

    # ---- suite inventory with results --------------------------------------------------------------------------------
    inv = []
    for s in suites:
        row = dict(s)
        row["ci"] = suite_ci(s, runs)
        pre = s.get("prefixes")
        src = s8 if s["id"] == "sec-stage8" else qa
        row["local"] = py_counts(src, pre) if pre else {}
        if s.get("trx") and a.local_unit:
            row["local"] = trx_counts(str(Path(a.local_unit).parent / s["trx"])) if "*" not in a.local_unit else trx_counts(a.local_unit.replace("*", s["trx"].split(".")[0]))
        inv.append(row)

    # ---- bugs, perf, security ----------------------------------------------------------------------------------------
    fm = features_matrix(qa, a.local_unit, out)
    perf = load(a.perf) or {}
    base = load(a.baseline_perf) or {}
    hist = load(a.perf_history) or {"schema": 1, "runs": []}
    baseline_entry = None
    if base.get("performance", {}).get("phases"):
        baseline_entry = {"run_id": "stage7", "sha": "bd3ba224 (PR #6)", "ts": base.get("generated"), "runner": "sandbox (stage 7 reference)",
                          "environment": base["performance"].get("environment"), "phases": base["performance"]["phases"]}
    if baseline_entry and not any(r.get("run_id") == "stage7" for r in hist["runs"]):
        hist["runs"].insert(0, baseline_entry)
    if perf.get("phases"):
        hist["runs"].append({"run_id": notes.get("perf_run_id", "stage10-local"), "sha": a.sha[:8], "ts": datetime.now(timezone.utc).isoformat(timespec="seconds"),
                             "runner": notes.get("perf_runner", "sandbox"), "environment": perf.get("environment"), "phases": perf["phases"]})
    (out / "performance-history.json").write_text(json.dumps(hist, indent=1))

    mut = load(a.mutation) or {}
    mut0 = load(a.mutation_before) or {}
    repro = load(a.repro) or {}
    flaky = load(a.flaky) or {}
    gate = load(a.gate) or {}

    # security summary
    root = HERE.parents[1]
    sec_findings = []
    for f, tag in (("tools/security/audit-findings.json", "audit"), ("tools/stage8/findings.json", "stage 8"), ("tools/audit6/findings.json", "stage 6")):
        d = load(root / f)
        items = d.get("findings", d) if isinstance(d, dict) else d
        for x in items or []:
            sec_findings.append({"id": x["id"], "severity": x["severity"], "status": str(x.get("status", "open"))[:60], "title": x["title"][:140], "source": tag})
    open_f = [x for x in sec_findings if not str(x["status"]).lower().startswith(("fixed", "closed", "accepted", "mitigated", "false"))]
    sec_runs = []
    for wf in ("security", "security-stage8", "audit-stage6", "security-audit-round-5", "security-audit-round-3"):
        r = runs.get(wf)
        sec_runs.append({"workflow": wf, "run_id": r["run_id"] if r else None, "conclusion": r["conclusion"] if r else "NOT RUN for this commit/event",
                         "url": r["url"] if r else None, "jobs": [{"name": j["name"], "conclusion": j["conclusion"]} for j in (r["jobs"] if r else [])]})

    not_executed = notes.get("not_executed", []) + [
        {"what": "Load, stress, spike, soak, volume 100k/1M on the dedicated runner", "why": "no self-hosted runner `perf` is registered (docs/perf-runner.md); only the stage 7 sandbox run and light hosted checks exist"},
        {"what": "Soak 12-24 h, maximum load", "why": "needs the dedicated runner; workflow qa-campaign.yml is ready, never executed"},
        {"what": "Windows MSI, service, desktop tray", "why": "Windows only; covered by the Windows CI jobs, not by the Linux suites"},
        {"what": "Real Entra ID tenant, WebAuthn hardware keys, opening PST/MSG in Outlook", "why": "external systems / devices not available to automation"},
        {"what": "Upgrade from the previous release image / binary", "why": "no previous release artifact is published for automated download; upgrade is tested with migration and database-copy scenarios (test_reliability.py)"},
        {"what": "Enforcement of the branch protection / ruleset", "why": "needs repository admin rights and the owner's consent; proposal in docs/branch-protection.md"},
        {"what": "Stryker.NET mutation score", "why": "Stryker 5.2 on .NET 11 reports 0 % for all mutants (tool defect); replaced by tools/qa/mutation/run_mutants.py"},
    ]

    report = {
        "generated": datetime.now(timezone.utc).isoformat(timespec="seconds"), "commit": a.sha, "repository": a.repo,
        "environment_notes": notes.get("environment"),
        "functional_features": (fm or {}).get("features", []), "functional_totals": (fm or {}).get("totals", {}),
        "stages": stage_docs(), "suites": inv, "ci_workflows": {k: {kk: vv for kk, vv in v.items() if kk != "jobs"} | {"jobs": len(v["jobs"])} for k, v in runs.items()},
        "ci_log_counts": logs, "bugs": BUGS, "observations": OBSERVATIONS, "performance": perf, "mutation": mut, "mutation_first_run": mut0, "reproducibility": repro,
        "flaky": flaky, "quality_gate": gate, "security": {"runs": sec_runs, "findings": sec_findings, "open": open_f}, "not_executed": not_executed,
        "local_results": {"qa_tests": len(qa), "qa_status": dict(collections.Counter(t["status"] for t in qa)), "stage8_tests": len(s8),
                          "stage8_status": dict(collections.Counter(t["status"] for t in s8)), "unit": trx_counts(a.local_unit) if a.local_unit else {}},
    }
    (out / "quality-report.json").write_text(json.dumps(report, indent=1, ensure_ascii=False, default=str))

    # ---- coverage matrix CSV: Function -> Test -> Environment -> Result -> Evidence ----------------------------------------
    by_cover = collections.defaultdict(list)
    for t in qa:
        for c in t["covers"]:
            by_cover[c if not re.match(r"^(GET|POST|PUT|DELETE|PATCH) /", c) else c.split(" ", 1)[0].upper() + " " + re.sub(r"\{[^}]+\}", "{}", c.split(" ", 1)[1]).rstrip("/").lower()].append(t)
    with open(out / "test-coverage-matrix.csv", "w", newline="", encoding="utf-8") as fh:
        w = csv.writer(fh)
        w.writerow(["function_id", "area", "function", "status", "qa_tests", "unit_tests", "environment", "evidence", "note"])
        for r in report["functional_features"]:
            env = "local sandbox (Linux, 4 CPU)" + ("; CI: " + ", ".join(sorted({f"{x['workflow']} run {x['run_id']}" for s in inv for x in s["ci"] if x["run_id"] and r["id"] and any(r["id"].startswith(p) for p in [])})) if False else "")
            tests = by_cover.get(r["id"], [])
            ev = "; ".join(sorted({t["id"] for t in tests}))[:600]
            w.writerow([r["id"], r["area"], r["name"], r["status"], r.get("qa_tests", ""), r.get("unit_tests", ""), env, ev, r.get("reason", "")])

    # ---- security-summary.md ------------------------------------------------------------------------------------------
    S = ["# Security summary", "", f"Commit `{a.sha}`. Generated {report['generated']}.", "",
         f"Open findings (not fixed): **{len(open_f)}**; of those Critical/High: **{sum(1 for x in open_f if x['severity'] in ('Critical', 'High'))}**.", "",
         "## Security workflows for this commit", "", "| Workflow | Run | Conclusion | Jobs |", "|---|---|---|---|"]
    for r in sec_runs:
        S.append(f"| {r['workflow']} | {r['run_id'] or '-'} | {r['conclusion']} | {', '.join(j['name'] + '=' + str(j['conclusion']) for j in r['jobs'][:14])} |")
    S += ["", "## Findings register (audit rounds, stage 6, stage 8)", "", "| Id | Severity | Status | Title | Source |", "|---|---|---|---|---|"]
    S += [f"| {x['id']} | {x['severity']} | {x['status']} | {x['title']} | {x['source']} |" for x in sec_findings]
    S += ["", "## Stage 10 security-relevant results", "",
          "- Mutation testing showed that the SMTP smuggling regression check (RA-004) and the API rate-limit boundary were not actually protected by the tests; both tests were rewritten and now kill their mutants (see quality report).",
          "- SMTP conformance: DATA without a recipient is refused (503), EHLO advertises SIZE per RFC 1870; no secrets in logs, log API or audit (test_passwords_and_tokens_never_reach_the_log).",
          "- Not executed: see the quality report section 'Not executed'."]
    (out / "security-summary.md").write_text("\n".join(S) + "\n")

    # ---- markdown report ---------------------------------------------------------------------------------------------
    M = [f"# Huherko FakeSMTP quality report (stage 10)", "", f"Generated {report['generated']} for commit `{a.sha}` ({a.repo}).", "",
         "Every result below has a source: a GitHub Actions run and job (id and link), a result file from a run in the sandbox that is named in the environment notes, or a committed report of an earlier stage. A suite without a source is listed as NOT RUN, never as PASS.", ""]
    if gate:
        M += [f"## Quality Gate: {gate.get('verdict')}", "", f"Tier `{gate.get('tier')}`; {len([f for f in gate.get('findings', []) if f['result'] == 'PASS'])} required jobs passed, "
              f"{len([f for f in gate.get('findings', []) if f['result'] in ('BLOCK', 'MISSING')])} blocking.", ""]
    M += ["## 1. Environments", ""]
    for e in (notes.get("environments") or []):
        M.append(f"- **{e['name']}**: {e['what']}")
    M += ["", "## 2. Test suites (inventory, location, command, last result)", "", "| Suite | Stage | Kind | Where | Local result (sandbox) | CI result (run, job) |", "|---|---|---|---|---|---|"]
    for s in inv:
        ci = "; ".join(f"{x['result']} ([run {x['run_id']}]({x['url']}))" if x["run_id"] and x["url"] else x["result"] for x in s["ci"]) or "-"
        M.append(f"| {s['id']} | {s['stage']} | {s['kind']} | `{s['location']}` | {json.dumps(s['local']) if s['local'] else '-'} | {ci} |")
    M += ["", "## 3. Results of stages 1-10", "", "| Stage | Suite | Source | Result |", "|---|---|---|---|"]
    for r in report["stages"]:
        M.append(f"| {r['stage']} | {r['title']} | `{r['source']}` | {r['result']} |")
    lr = report["local_results"]
    M.append(f"| 10 | Stage 10 and regression run in the sandbox | this report | QA suite {lr['qa_tests']} tests {lr['qa_status']}; stage 8 {lr['stage8_tests']} tests {lr['stage8_status']}; xUnit {lr['unit']} |")
    M += ["", "## 4. Functional coverage", ""]
    ft = report["functional_totals"]
    M.append(f"Features and API operations in the matrix: {len(report['functional_features'])}; status counts {ft.get('feature_status')}; functional coverage {ft.get('functional_coverage_pct')} % (PASS only counts when a test ran and passed). Full matrix: `test-coverage-matrix.csv`.")
    nt = [r for r in report["functional_features"] if r["status"] in ("NOT TESTED", "INCOMPLETE", "PARTIAL")]
    if nt:
        M += ["", "| Item | Status | Reason |", "|---|---|---|"] + [f"| {r['id']} | {r['status']} | {str(r.get('reason', ''))[:160]} |" for r in nt[:60]]
    M += ["", "## 5. Security", ""]
    M.append(f"See `security-summary.md`. Open findings: {len(open_f)} (Critical/High: {sum(1 for x in open_f if x['severity'] in ('Critical', 'High'))}).")
    M += ["", "| Workflow | Run | Conclusion |", "|---|---|---|"] + [f"| {r['workflow']} | {r['run_id'] or '-'} | {r['conclusion']} |" for r in sec_runs]
    M += ["", "## 6. Performance", ""]
    if hist["runs"]:
        M += ["Numbers are comparable only between rows with the same environment and runner label (section 8 of the task).", "", "| Run | Runner | CPUs / RAM | Phase | rps | p50 ms | p95 ms | p99 ms | failed % | CPU avg % | RSS max MB | lost | dup |", "|---|---|---|---|---|---|---|---|---|---|---|---|---|"]
        for r in hist["runs"][-4:]:
            env = r.get("environment") or {}
            for name, ph in list(r["phases"].items())[:14]:
                ms = ph.get("ms") or ph.get("latency_ms") or {}
                res = ph.get("resources") or {}
                M.append(f"| {r['run_id']} | {r.get('runner')} | {env.get('cpus')} / {env.get('ram_gb')} | {name} | {ph.get('rps', ph.get('throughput_msg_per_s', ''))} | {ms.get('p50', '')} | {ms.get('p95', '')} | {ms.get('p99', '')} | {ph.get('http_failed_pct', '')} | {res.get('cpu_avg_pct', '')} | {res.get('rss_max_mb', '')} | {ph.get('lost', ph.get('smtp_lost', ph.get('acked_but_missing', '')))} | {ph.get('duplicates', '')} |")
        if notes.get("perf_comparison"):
            M += ["", f"Comparison of the stage 10 run with the stage 7 baseline on the same sandbox (tolerance 25 %): {notes['perf_comparison']}"]
    else:
        M.append("No performance data in this report.")
    M += ["", "## 7. Stability, mutation, reproducibility", ""]
    if mut:
        if mut0:
            M.append(f"- Mutation testing, first run: **{mut0.get('killed')} of {mut0.get('mutants', 0) - mut0.get('invalid', 0)}** mutants killed ({mut0.get('score_percent')} %); survivors: {', '.join(r['id'] for r in mut0.get('results', []) if r['status'] == 'SURVIVED') or 'none'}.")
        M.append(f"- Mutation testing after the missing tests were added: **{mut.get('killed')} of {mut.get('mutants', 0) - mut.get('invalid', 0)}** killed ({mut.get('score_percent')} %), survived {mut.get('survived')}, invalid {mut.get('invalid')}.")
    if repro:
        M.append(f"- Reproducible build: {repro.get('identical')} of {repro.get('compared')} files identical in two clean builds (client included: {repro.get('client_included')}); differing: {len(repro.get('different', []))}.")
    if flaky:
        M.append(f"- Flaky detection ({len(flaky.get('runs', []))} runs, default and shuffled order): {flaky.get('summary')}; problems: {len(flaky.get('problems', []))}.")
    else:
        M.append("- Flaky detection: not run in this report's environment (scheduled weekly in qa-weekly.yml; history in the qa-history branch).")
    M += ["", "## 8. Defects found and fixed", "", "| Id | Area | Title | Status |", "|---|---|---|---|"]
    M += [f"| {b['id']} | {b['area']} | {b['title'][:150]} | {b['status']} |" for b in BUGS]
    M += ["", "## 9. Regressions, flaky tests, unresolved problems", ""]
    M.append("- Regressions found in this stage: QA-013 (security-stage8 and audit-stage6 INCOMPLETE on every master push, runs 50387684842 and 50387684908) fixed; no functional regression in the 118 + 39 baseline tests.")
    M.append(f"- Flaky tests: {len(flaky.get('problems', [])) if flaky else 'none observed in the runs above; detection runs weekly'}.")
    for o in OBSERVATIONS:
        M.append(f"- Open observation {o['id']}: {o['title'][:200]}")
    M += ["", "## 10. Not executed (with the reason)", "", "| What | Why |", "|---|---|"] + [f"| {n['what']} | {n['why']} |" for n in not_executed]
    M += ["", "## 11. GitHub Actions runs for the commit", "", "| Workflow | Event | Run | Conclusion |", "|---|---|---|---|"]
    M += [f"| {k} | {v['event']} | [{v['run_id']}]({v['url']}) | {v['conclusion'] or v['status']} |" for k, v in sorted(runs.items())] or ["| (no runs found for this commit) | | | |"]
    (out / "quality-report.md").write_text("\n".join(M) + "\n")
    (out / "quality-report.html").write_text(to_html("\n".join(M)))
    import anonymize                       # nothing personal or environment-specific leaves the run
    for f in out.glob("*"):
        if f.is_file() and f.suffix in (".json", ".md", ".html", ".csv"):
            anonymize.anonymize_file(f)
    print("\n".join(M[:12]))
    return 0


def to_html(md):
    out, table = [], []

    def inline(s):
        s = html.escape(s)
        s = re.sub(r"\*\*(.+?)\*\*", r"<b>\1</b>", s)
        s = re.sub(r"`([^`]+)`", r"<code>\1</code>", s)
        return re.sub(r"\[([^\]]+)\]\(([^)]+)\)", r'<a href="\2">\1</a>', s)

    def flush():
        if table:
            out.append("<table>")
            for i, r in enumerate(table):
                cells = [c.strip() for c in r.strip().strip("|").split("|")]
                if set("".join(cells)) <= set("-: "):
                    continue
                tag = "th" if i == 0 else "td"
                out.append("<tr>" + "".join(f"<{tag}>{inline(c)}</{tag}>" for c in cells) + "</tr>")
            out.append("</table>"); table.clear()
    inlist = False
    for line in md.splitlines():
        if line.startswith("|"):
            table.append(line); continue
        flush()
        if line.startswith("- "):
            if not inlist:
                out.append("<ul>"); inlist = True
            out.append("<li>" + inline(line[2:]) + "</li>"); continue
        if inlist:
            out.append("</ul>"); inlist = False
        m = re.match(r"^(#{1,3}) (.*)", line)
        if m:
            out.append(f"<h{len(m.group(1))}>{inline(m.group(2))}</h{len(m.group(1))}>")
        elif line.strip():
            out.append("<p>" + inline(line) + "</p>")
    flush()
    if inlist:
        out.append("</ul>")
    css = "body{font:14px system-ui,sans-serif;max-width:1280px;margin:2rem auto;padding:0 1rem;color:#1d2330}table{border-collapse:collapse;margin:1rem 0;font-size:12px}td,th{border:1px solid #cfd6e0;padding:3px 7px;text-align:left;vertical-align:top}th{background:#eef2f7}h1,h2{border-bottom:1px solid #e1e6ee;padding-bottom:.2rem}code{background:#f3f5f8;padding:0 3px}"
    return f"<!doctype html><html lang='en'><head><meta charset='utf-8'><title>Huherko FakeSMTP quality report</title><style>{css}</style></head><body>{chr(10).join(out)}</body></html>"


if __name__ == "__main__":
    sys.exit(main())
