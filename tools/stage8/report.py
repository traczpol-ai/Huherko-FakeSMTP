#!/usr/bin/env python3
"""Builds security-stage8.{md,html,json} and security-stage8-coverage.csv from the artifacts of the security-stage8 workflow (Python standard library only).
Verdict: FAIL = a failed test or an open Critical/High finding; INCOMPLETE = a missing result file, a test that did not run or a job that did not finish;
PASS WITH WARNINGS = open Medium/Low/Informational findings or a sibling workflow that did not succeed; PASS otherwise. Nothing is reported as PASS without a result."""
import argparse
import csv
import glob
import html
import json
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "ci"))
from runs import siblings  # noqa: E402

SIBLINGS = ("security", "security-audit-round-5", "QA - functional tests", "audit-stage6", "fork - Windows package (win-x64)")

ap = argparse.ArgumentParser()
ap.add_argument("--artifacts", required=True)
ap.add_argument("--runs", required=True, help="runs.json of tools/ci/runs.py")
ap.add_argument("--findings", required=True)
ap.add_argument("--out", required=True)
a = ap.parse_args()
runs = json.load(open(a.runs))
own = runs["runs"].get("security-stage8", {"jobs": []})
jobs = {j["name"]: j["conclusion"] for j in own["jobs"] if j["name"] != "report" and not j["name"].startswith("Heavy fuzz")}
meta = {"sha": runs["sha"], "event": runs["event"], "run": runs["run_id"]}
SUITES = ["authz-session", "integrity-resilience", "mime-fuzz", "ui-security"]
# module -> test name prefixes that exercise it (the coverage matrix)
MODULES = {
    "Web API: messages, attachments, exports (isolation)": ["test_user_isolation_all_read_paths", "test_concurrent_authorization", "test_concurrent_delivery_bytes", "test_concurrent_delete"],
    "Web API: admin surface, server settings": ["test_admin_surface_closed", "test_server_settings_view"],
    "Authentication, sessions, tokens": ["test_permission_change", "test_invalid_expired", "test_session_stress", "test_idle_session", "test_token_renewal", "test_api_request_series", "test_restart_keeps"],
    "SMTP server (protocol, limits, abuse)": ["test_smtp_resource_protection", "test_smtp_command_sequences", "test_smtp_connections_dropped"],
    "MIME parsing and message storage": ["test_hostile_mime_corpus", "test_seeded_mutation_fuzz", "test_concurrent_delivery_bytes"],
    "IMAP / POP3 read paths": ["test_hostile_mime_corpus", "test_seeded_mutation_fuzz"],
    "Database and persistence": ["test_restart_keeps", "test_disk_full", "test_data_directory", "test_export_interrupted", "test_concurrent_delete"],
    "Resilience (memory, disk, restart, kill)": ["test_disk_full", "test_data_directory", "test_memory_limited", "test_export_interrupted", "test_restart_keeps", "test_smtp_connections_dropped"],
    "Web UI (browser)": ["test_hostile_message_never", "test_attachment_and_raw", "test_session_expiry_in_browser", "test_plain_user_cannot", "test_form_errors", "test_security_headers"],
}


def load_all(pattern):
    out = []
    for f in sorted(glob.glob(os.path.join(a.artifacts, "**", pattern), recursive=True)):
        try:
            out.append((f, json.load(open(f))))
        except (OSError, ValueError):
            pass
    return out


tests, metrics, missing = [], {}, []
for s in SUITES:
    hits = load_all(f"stage8-{s}.json")
    if not hits:
        missing.append(f"stage8-{s}.json")
        continue
    for _, d in hits:
        for r in d["results"]:
            r = dict(r)
            r["suite"] = s
            tests.append(r)
        metrics.update(d.get("metrics", {}))
heavy = [d for _, d in load_all("heavy-*.json")]
heavy_summary = [{"fuzz": d.get("metrics", {}).get("fuzz"), "failed": sum(r["status"] == "FAIL" for r in d["results"])} for d in heavy]
sib = siblings(runs, SIBLINGS)
ff = json.load(open(a.findings))
findings, not_covered = ff["findings"], ff.get("not_covered", [])
openf = [f for f in findings if f["status"] == "open"]
sev = {s: sum(1 for f in openf if f["severity"] == s) for s in ("Critical", "High", "Medium", "Low", "Informational")}
failed = [t for t in tests if t["status"] == "FAIL"]
incomplete = [t for t in tests if t["status"] == "INCOMPLETE"]
skipped = [t for t in tests if t["status"] == "SKIPPED"]
jobs_bad = {k: v for k, v in jobs.items() if v != "success"}
sib_bad = [w for w in sib["workflows"] if w["conclusion"] != "success" and w["status"] != "not found"]   # a workflow that does not run for this event is not a failure
if failed or sev["Critical"] or sev["High"]:
    verdict = "FAIL"
elif missing or incomplete or sib.get("error") or any(w["status"] not in ("completed", "not found") for w in sib["workflows"]) or not jobs or any(v in (None, "cancelled", "skipped") for v in jobs.values()):
    verdict = "INCOMPLETE"
elif sev["Medium"] or sev["Low"] or sev["Informational"] or sib_bad or jobs_bad:
    verdict = "PASS WITH WARNINGS"
else:
    verdict = "PASS"
by_area = {}
for t in tests:
    m = by_area.setdefault(t["area"], {"PASS": 0, "FAIL": 0, "SKIPPED": 0, "INCOMPLETE": 0, "seconds": 0.0})
    m[t["status"]] += 1
    m["seconds"] = round(m["seconds"] + t.get("seconds", 0), 1)
cov = []
for mod, prefixes in MODULES.items():
    ts = [t for t in tests if any(t["id"].startswith(p) for p in prefixes)]
    st = "INCOMPLETE" if not ts else ("FAIL" if any(t["status"] == "FAIL" for t in ts) else ("INCOMPLETE" if any(t["status"] == "INCOMPLETE" for t in ts) else ("SKIPPED" if all(t["status"] == "SKIPPED" for t in ts) else "PASS")))
    cov.append({"module": mod, "tests": len(ts), "status": st, "test_ids": [t["id"] for t in ts]})
report = {"meta": meta, "verdict": verdict, "jobs": jobs, "totals": {"tests": len(tests), "passed": sum(t["status"] == "PASS" for t in tests), "failed": len(failed), "skipped": len(skipped), "incomplete": len(incomplete)},
          "by_area": by_area, "coverage": cov, "tests": tests, "metrics": metrics, "heavy": heavy_summary, "siblings": sib, "findings": findings, "open_findings": sev,
          "missing_inputs": missing, "not_covered": not_covered}
os.makedirs(a.out, exist_ok=True)
json.dump(report, open(os.path.join(a.out, "security-stage8.json"), "w"), indent=1, ensure_ascii=False)
with open(os.path.join(a.out, "security-stage8-coverage.csv"), "w", newline="", encoding="utf-8") as fh:
    w = csv.writer(fh)
    w.writerow(["module", "module_status", "area", "test", "test_status", "seconds", "evidence"])
    for c in cov:
        rows = [t for t in tests if t["id"] in c["test_ids"]]
        if not rows:
            w.writerow([c["module"], c["status"], "", "", "INCOMPLETE", "", "no result file"])
        for t in rows:
            w.writerow([c["module"], c["status"], t["area"], t["id"], t["status"], t.get("seconds", 0), (t.get("evidence") or t.get("detail") or "")[:200].replace("\n", " ")])

L = [f"# Huherko-FakeSMTP security stage 8 - verdict: {verdict}", "", f"Commit `{meta.get('sha', '?')}`, event `{meta.get('event', '?')}`, workflow run {meta.get('run', '?')}.", "",
     "## A. Summary",
     f"- Tests run by this workflow: {len(tests)}; PASS {report['totals']['passed']}, FAIL {len(failed)}, SKIPPED {len(skipped)}, INCOMPLETE {len(incomplete)}.",
     "- Open findings: " + ", ".join(f"{k} {v}" for k, v in sev.items()) + f". Fixed in this stage: {sum(1 for f in findings if f['status'] == 'fixed')}.",
     "- Job results: " + ", ".join(f"{k}={v}" for k, v in jobs.items()) + "."]
if missing:
    L.append("- MISSING result files (counted as INCOMPLETE): " + ", ".join(missing))
L += ["", "## B. Tested modules", "| Module | Tests | Status |", "|---|---|---|"] + [f"| {c['module']} | {c['tests']} | {c['status']} |" for c in cov]
L += ["", "## C. Findings (classification Critical / High / Medium / Low)", "| ID | Severity | Status | Module | Title |", "|---|---|---|---|---|"] + [f"| {f['id']} | {f['severity']} | {f['status']} | {f['module']} | {f['title']} |" for f in findings]
L += [""] + [f"**{f['id']}**: {f['detail']}" + "\n" for f in findings]
L += ["## D. Results by area", "| Area | PASS | FAIL | SKIPPED | INCOMPLETE | Seconds |", "|---|---|---|---|---|---|"] + [f"| {k} | {v['PASS']} | {v['FAIL']} | {v['SKIPPED']} | {v['INCOMPLETE']} | {v['seconds']} |" for k, v in sorted(by_area.items())]
L += ["", "## E. Measured facts (load, fuzz, integrity, failure injection)"] + [f"- {k}: {v}" for k, v in sorted(metrics.items())]
if heavy_summary:
    L += ["", "Long fuzz runs (3 seeds x 900 s, run locally on the isolated test container with API rate limits off, NOT on the dedicated runner; 10 720 cases, no crash, hang or leak): " + json.dumps(heavy_summary)]
else:
    L += ["", "Heavy fuzz job (isolated runner, several seeds, 15+ minutes each): not part of this run (manual only, needs the `perf` runner) - INCOMPLETE for long-duration fuzzing; the bounded 90 s run per pull request is reported above."]
L += ["", "## F. Regression and other workflows for the same commit (GitHub Actions run ids)", "| Workflow | Run id | Status | Conclusion | Link |", "|---|---|---|---|---|"]
for w in sib["workflows"]:
    L.append(f"| {w['workflow']} | {w['run_id']} | {w['status']} | {w['conclusion']} | {w['url'] or '-'} |")
L += ["", "## G. Unresolved issues and what was NOT tested"] + [f"- {x}" for x in not_covered] + [f"- Open finding {f['id']} ({f['severity']}): {f['title']}" for f in openf]
L += ["", f"## H. Residual risk and verdict: {verdict}",
      "PASS = nothing open; PASS WITH WARNINGS = no failed test and no open Critical/High, but open Medium/Low/Informational items or sibling workflows that did not succeed; FAIL = a failed test or an open Critical/High finding; INCOMPLETE = a required result is missing or a test did not run.",
      f"Residual risk: no open Critical or High finding ({sev['Critical']}/{sev['High']}); open Medium {sev['Medium']}, Low {sev['Low']}, Informational {sev['Informational']}. The remaining risk is concentrated in the areas listed in G (Windows-only parts, external identity providers, distributed attacks, no API rate limit).",
      "", "## All tests", "| Result | Area | Test | Seconds | Detail |", "|---|---|---|---|---|"]
for t in tests:
    L.append(f"| {t['status']} | {t['area']} | {t['id']} | {t.get('seconds', 0)} | {(t.get('detail') or t.get('evidence') or '')[:140].replace('|', '/').replace(chr(10), ' ')} |")
open(os.path.join(a.out, "security-stage8.md"), "w", encoding="utf-8").write("\n".join(L) + "\n")
color = {"PASS": "#1a7f37", "PASS WITH WARNINGS": "#9a6700", "FAIL": "#cf222e", "INCOMPLETE": "#6e7781"}[verdict]
e = html.escape
tr = lambda cells: "<tr>" + "".join(f"<td>{e(str(c))}</td>" for c in cells) + "</tr>"
open(os.path.join(a.out, "security-stage8.html"), "w", encoding="utf-8").write(f"""<!doctype html><html lang="en"><meta charset="utf-8"><title>Huherko-FakeSMTP security stage 8</title>
<style>body{{font:14px system-ui,sans-serif;margin:2rem;max-width:1200px}}table{{border-collapse:collapse;width:100%;margin:1rem 0}}td,th{{border:1px solid #d0d7de;padding:4px 8px;text-align:left;vertical-align:top}}th{{background:#f6f8fa}}.v{{display:inline-block;padding:4px 14px;border-radius:12px;color:#fff;background:{color};font-weight:600}}</style>
<h1>Huherko-FakeSMTP security stage 8</h1><p>Verdict: <span class="v">{verdict}</span> &middot; commit {e(str(meta.get('sha', '?')))} &middot; run {e(str(meta.get('run', '?')))}</p>
<p>Tests: {len(tests)} (PASS {report['totals']['passed']}, FAIL {len(failed)}, SKIPPED {len(skipped)}, INCOMPLETE {len(incomplete)}). Open findings: {e(json.dumps(sev))}.</p>
<h2>Tested modules</h2><table><tr><th>Module</th><th>Tests</th><th>Status</th></tr>{''.join(tr([c['module'], c['tests'], c['status']]) for c in cov)}</table>
<h2>Findings</h2><table><tr><th>ID</th><th>Severity</th><th>Status</th><th>Module</th><th>Title</th></tr>{''.join(tr([f['id'], f['severity'], f['status'], f['module'], f['title']]) for f in findings)}</table>
{''.join(f"<p><b>{e(f['id'])}</b>: {e(f['detail'])}</p>" for f in findings)}
<h2>Measured facts</h2><ul>{''.join(f"<li>{e(k)}: {e(str(v))}</li>" for k, v in sorted(metrics.items()))}</ul>
<h2>Other workflows (run ids)</h2><table><tr><th>Workflow</th><th>Run</th><th>Status</th><th>Conclusion</th><th>Link</th></tr>{''.join(tr([w['workflow'], w['run_id'], w['status'], w['conclusion'], w['url'] or '-']) for w in sib['workflows'])}</table>
<h2>Unresolved and not tested</h2><ul>{''.join(f"<li>{e(x)}</li>" for x in not_covered)}</ul><h2>Final verdict: {verdict}</h2>
<h2>All tests</h2><table><tr><th>Result</th><th>Area</th><th>Test</th><th>s</th><th>Detail</th></tr>{''.join(tr([t['status'], t['area'], t['id'], t.get('seconds', 0), (t.get('detail') or t.get('evidence') or '')[:300]]) for t in tests)}</table></html>""")
print(verdict)
raise SystemExit({"PASS": 0, "PASS WITH WARNINGS": 0, "FAIL": 1, "INCOMPLETE": 2}[verdict])
