#!/usr/bin/env python3
"""Builds audit-stage6.{md,html,json} from the artifacts of the audit-stage6 workflow. Python 3 standard library only.
Verdict: FAIL = a failed test or an open Critical/High finding; INCOMPLETE = a test that did not run, a missing input or a job that did not finish
(never reported as PASS); PASS WITH WARNINGS = open Medium/Low findings or another workflow that did not succeed; PASS otherwise."""
import argparse, glob, html, json, os, re, sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "ci"))
from runs import siblings  # noqa: E402

SIBLINGS = ("security", "security-audit-round-5", "fork - Windows package (win-x64)")

ap = argparse.ArgumentParser()
ap.add_argument("--artifacts", required=True)
ap.add_argument("--runs", default="", help="runs.json of tools/ci/runs.py")
ap.add_argument("--findings", required=True)
ap.add_argument("--prior", default="")
ap.add_argument("--from-json", default="", help="re-render md/html from an existing audit-stage6.json")
ap.add_argument("--out", required=True)
a = ap.parse_args()
if a.from_json:
    _r = json.load(open(a.from_json))
    a.artifacts = "/nonexistent"
    jobs, meta = _r["jobs"], _r["meta"]
else:
    runs = json.load(open(a.runs))
    own = runs["runs"].get("audit-stage6", {"jobs": []})
    jobs = {j["name"].partition(" (")[0]: j["conclusion"] for j in own["jobs"] if j["name"] != "report"}
    meta = {"sha": runs["sha"], "event": runs["event"], "run": runs["run_id"]}


def load(name):
    hits = glob.glob(os.path.join(a.artifacts, "**", name), recursive=True)
    return json.load(open(hits[0])) if hits else None


pen = load("pentest.json")
pen_ids = {}
for r in (pen or {}).get("results", []):
    pen_ids.setdefault(r["id"], []).append(r["status"])
prior = json.load(open(a.prior))["findings"] if a.prior and os.path.exists(a.prior) else []
regression = []
for f in prior:
    ids = sorted({x for x in re.findall(r"\b[A-Z][A-Z0-9]+(?:-[A-Z0-9]+)+\b", f.get("retest", "")) if x in pen_ids})
    xunit = re.findall(r"\b\w+Tests?\b", f.get("retest", ""))
    res = [f"{i}={'PASS' if all(x == 'PASS' for x in pen_ids[i]) else 'FAIL'} (x{len(pen_ids[i])})" for i in ids]
    state = "FAIL" if any("FAIL" in x for x in res) else ("PASS" if res else ("xUnit only" if xunit else "no automated retest"))
    regression.append({"id": f["id"], "severity": f["severity"], "status": f["status"][:60], "title": f["title"][:110], "pentest_checks": res, "xunit_classes": sorted(set(xunit))[:4], "result": state})
inv = load("inventory.json")
tests, metrics, missing = [], {}, []
_pen_total = len((pen or {}).get("results", []))
for label, fn in (("functional", "functional.json"), ("post-restart", "post-restart.json"), ("corrupt-db", "corrupt-db.json"), ("ui", "ui-results.json"), ("unit-extra", "unit-extra.json")):
    d = load(fn)
    if d is None:
        missing.append(fn)
        continue
    for r in d["results"]:
        r = dict(r)
        r["suite"] = label
        tests.append(r)
    metrics.update(d.get("metrics", {}))
sib = _r["siblings"] if a.from_json else siblings(runs, SIBLINGS)
_ff = json.load(open(a.findings))
findings = _ff["findings"]
not_covered = _r.get("not_covered", []) if a.from_json else _ff.get("not_covered", [])
openf = [f for f in findings if f.get("status", "open") == "open"]
sev_open = {s: sum(1 for f in openf if f["severity"] == s) for s in ("Critical", "High", "Medium", "Low", "Informational")}
if a.from_json:
    tests, metrics, missing, inv, sib, findings = _r["tests"], _r["metrics"], _r["missing_inputs"], _r["inventory"] and {"summary": _r["inventory"]["summary"], "tests": _r["inventory"]["tests"], "frontend": _r["inventory"]["frontend"], "backend_modules": _r["inventory"]["backend_modules"]}, _r["siblings"], _r["findings"]
    regression = _r["regression"]
    openf = [f for f in findings if f.get("status", "open") == "open"]
    sev_open = {s_: sum(1 for f in openf if f["severity"] == s_) for s_ in ("Critical", "High", "Medium", "Low", "Informational")}
failed = [t for t in tests if t["status"] == "FAIL"]
errored = [t for t in tests if t["status"] == "ERROR"]
jobs_bad = {k: v for k, v in jobs.items() if v not in ("success",)}
sib_bad = [w for w in sib["workflows"] if w["conclusion"] != "success" and w["status"] != "not found"]   # a workflow that does not run for this event is not a failure
reg_fail = [r for r in regression if r["result"] == "FAIL"]
if pen is None and not a.from_json:
    missing.append("pentest.json (security workflow artifact)")
if failed or reg_fail or sev_open["Critical"] or sev_open["High"]:
    verdict = "FAIL"
elif errored or missing or inv is None or sib.get("error") or any(w["status"] not in ("completed", "not found") for w in sib["workflows"]) or not jobs or any(v in (None, "cancelled", "skipped") for v in jobs.values()):
    verdict = "INCOMPLETE"
elif sev_open["Medium"] or sev_open["Low"] or sib_bad:
    verdict = "PASS WITH WARNINGS"
else:
    verdict = "PASS"
by_module = {}
for t in tests:
    m = by_module.setdefault(t["module"], {"pass": 0, "fail": 0, "error": 0, "seconds": 0.0})
    m[{"PASS": "pass", "FAIL": "fail", "ERROR": "error"}[t["status"]]] += 1
    m["seconds"] = round(m["seconds"] + t.get("seconds", 0), 2)
report = {"meta": meta, "verdict": verdict, "jobs": jobs, "inventory": inv and {"summary": inv["summary"], "tests": inv["tests"], "frontend": inv["frontend"], "backend_modules": inv["backend_modules"]},
          "tests": tests, "regression": regression, "pentest_checks_total": _pen_total, "by_module": by_module, "metrics": metrics, "siblings": sib, "findings": findings, "open_findings": sev_open, "missing_inputs": missing, "not_covered": not_covered,
          "totals": {"tests": len(tests), "passed": sum(t["status"] == "PASS" for t in tests), "failed": len(failed), "errors": len(errored)}}
os.makedirs(a.out, exist_ok=True)
if not a.from_json:
    json.dump(report, open(os.path.join(a.out, "audit-stage6.json"), "w"), indent=1, ensure_ascii=False)

L = [f"# Huherko-FakeSMTP audit, stage 6 - verdict: {verdict}", "",
     f"Commit `{report['meta'].get('sha', '?')}`, event `{report['meta'].get('event', '?')}`, run {report['meta'].get('run', '?')}.", "",
     "## A. Summary", f"- Tests executed by this workflow: {len(tests)}; passed {report['totals']['passed']}, failed {len(failed)}, did not run (ERROR) {len(errored)}.",
     f"- Open findings: " + ", ".join(f"{k} {v}" for k, v in sev_open.items()) + ".", f"- Job results: " + ", ".join(f"{k}={v}" for k, v in jobs.items()) + "."]
if missing:
    L.append("- MISSING result files (counted as INCOMPLETE): " + ", ".join(missing))
if inv:
    s = inv["summary"]
    L += ["", "## B. Inventory", f"- {s['endpoints']} HTTP endpoints in {s['controllers']} controllers ({s['anonymous']} anonymous by design); {len(inv['backend_modules'])} server modules; {inv['frontend']['views']} Vue components.",
          f"- Automated tests in the repository: {inv['tests']['dotnet_test_methods']} xUnit methods in {inv['tests']['dotnet_test_files']} files, {inv['tests']['smtpserver_test_files']} SMTP-library test files, {inv['tests']['node_tests']} node test files."]
L += ["", "## B. Functional coverage by module", "| Module | Pass | Fail | Not run | Seconds |", "|---|---|---|---|---|"]
for m, v in sorted(by_module.items()):
    L.append(f"| {m} | {v['pass']} | {v['fail']} | {v['error']} | {v['seconds']} |")
L += ["", "## C. Security findings (open and closed)", "| ID | Severity | Status | Title |", "|---|---|---|---|"]
for f in findings:
    L.append(f"| {f['id']} | {f['severity']} | {f.get('status', 'open')} | {f['title']} |")
if not findings:
    L.append("| - | - | - | none recorded |")
for f in findings:
    if f.get("detail"):
        L.append(f"\n**{f['id']}** ({f.get('module', '')}): {f['detail']}")
L += ["", "## D. Performance (measured on a GitHub-hosted runner, bounded load)"]
for k, v in sorted(metrics.items()):
    L.append(f"- {k}: {json.dumps(v)}")
L += ["", "## E. Regression of earlier findings (audits 1-5)", f"Pentest checks of the `security` workflow read for this commit: {_pen_total if not a.from_json else _r.get('pentest_checks_total')}.", "",
      "| Finding | Severity | Fix status | Regression result | Evidence |", "|---|---|---|---|---|"]
for r in regression:
    L.append(f"| {r['id']} | {r['severity']} | {r['status']} | {r['result']} | {', '.join(r['pentest_checks']) or ', '.join(r['xunit_classes']) or '-'} |")
L += ["", "## F. Other workflows for the same commit", "| Workflow | Status | Conclusion | Link |", "|---|---|---|---|"]
for w in sib["workflows"]:
    L.append(f"| {w['workflow']} | {w['status']} | {w['conclusion']} | {w['url'] or '-'} |")
L += ["", "## G. Unresolved issues and what was NOT tested"] + [f"- {x}" for x in not_covered] + [f"- Open finding {f['id']} ({f['severity']}): {f['title']}" for f in openf]
L += ["", f"## H. Final verdict: {verdict}", "PASS = nothing open; PASS WITH WARNINGS = no failed test and no open Critical/High/Medium, but open Low/Informational items or untested areas listed in G; FAIL = a failed test or open Critical/High; INCOMPLETE = a test did not run.",
      "", "## All tests", "| Result | ID | Module | Name | Seconds | Evidence |", "|---|---|---|---|---|---|"]
for t in tests:
    L.append(f"| {t['status']} | {t['id']} | {t['module']} | {t['name']} | {t.get('seconds', 0)} | {t['evidence'][:160].replace('|', '/')} |")
open(os.path.join(a.out, "audit-stage6.md"), "w", encoding="utf-8").write("\n".join(L) + "\n")
color = {"PASS": "#1a7f37", "PASS WITH WARNINGS": "#9a6700", "FAIL": "#cf222e", "INCOMPLETE": "#6e7781"}[verdict]
body = "".join(f"<p>{html.escape(x)}</p>" if not x.startswith(("|", "#", "-")) else "" for x in L[:0])
rows = "".join(f"<tr><td>{html.escape(t['status'])}</td><td>{html.escape(t['id'])}</td><td>{html.escape(t['module'])}</td><td>{html.escape(t['name'])}</td><td>{t.get('seconds', 0)}</td><td>{html.escape(t['evidence'][:300])}</td></tr>" for t in tests)
frows = "".join(f"<tr><td>{html.escape(f['id'])}</td><td>{html.escape(f['severity'])}</td><td>{html.escape(f.get('status', 'open'))}</td><td>{html.escape(f['title'])}</td></tr>" for f in findings)
srows = "".join(f"<tr><td>{html.escape(w['workflow'])}</td><td>{w['status']}</td><td>{w['conclusion']}</td><td>{html.escape(w['url'] or '-')}</td></tr>" for w in sib["workflows"])
mrows = "".join(f"<tr><td>{html.escape(m)}</td><td>{v['pass']}</td><td>{v['fail']}</td><td>{v['error']}</td><td>{v['seconds']}</td></tr>" for m, v in sorted(by_module.items()))
rrows = "".join(f"<tr><td>{html.escape(r['id'])}</td><td>{r['severity']}</td><td>{html.escape(r['status'])}</td><td>{r['result']}</td><td>{html.escape(', '.join(r['pentest_checks']) or ', '.join(r['xunit_classes']) or '-')}</td></tr>" for r in regression)
nc_html = "".join(f"<li>{html.escape(x)}</li>" for x in not_covered)
perf = "".join(f"<li>{html.escape(k)}: <code>{html.escape(json.dumps(v))}</code></li>" for k, v in sorted(metrics.items()))
open(os.path.join(a.out, "audit-stage6.html"), "w", encoding="utf-8").write(f"""<!doctype html><html lang="en"><meta charset="utf-8"><title>Huherko-FakeSMTP audit stage 6</title>
<style>body{{font:14px system-ui,sans-serif;margin:2rem;max-width:1200px}}table{{border-collapse:collapse;width:100%;margin:1rem 0}}td,th{{border:1px solid #d0d7de;padding:4px 8px;text-align:left;vertical-align:top}}th{{background:#f6f8fa}}.v{{display:inline-block;padding:4px 14px;border-radius:12px;color:#fff;background:{color};font-weight:600}}</style>
<h1>Huherko-FakeSMTP audit, stage 6</h1><p>Verdict: <span class="v">{verdict}</span></p>
<p>Tests: {len(tests)} (passed {report['totals']['passed']}, failed {len(failed)}, not run {len(errored)}). Open findings: {html.escape(json.dumps(sev_open))}. Commit {html.escape(str(report['meta'].get('sha', '?')))}.</p>
<h2>Coverage by module</h2><table><tr><th>Module</th><th>Pass</th><th>Fail</th><th>Not run</th><th>Seconds</th></tr>{mrows}</table>
<h2>Security findings</h2><table><tr><th>ID</th><th>Severity</th><th>Status</th><th>Title</th></tr>{frows}</table>
<h2>Regression of earlier findings</h2><table><tr><th>Finding</th><th>Severity</th><th>Fix status</th><th>Result</th><th>Evidence</th></tr>{rrows}</table>
<h2>Performance</h2><ul>{perf}</ul>
<h2>Unresolved issues and not tested</h2><ul>{nc_html}</ul><h2>Final verdict: {verdict}</h2><h2>Other workflows (same commit)</h2><table><tr><th>Workflow</th><th>Status</th><th>Conclusion</th><th>Link</th></tr>{srows}</table>
<h2>All tests</h2><table><tr><th>Result</th><th>ID</th><th>Module</th><th>Name</th><th>s</th><th>Evidence</th></tr>{rows}</table></html>""")
print(verdict)
raise SystemExit({"PASS": 0, "PASS WITH WARNINGS": 0, "FAIL": 1, "INCOMPLETE": 2}[verdict])
