#!/usr/bin/env python3
"""Builds security-report.{json,md,html} from scanner outputs (standard library only).

Rules (see docs/security-testing.md):
  * a scanner that did not run or whose output cannot be read is INCOMPLETE, never PASSED;
  * Critical / High findings that are not triaged as false positives fail the gate (exit 1);
  * INCOMPLETE required scanners fail the gate too (exit 2) - an unscanned tree is not a passed tree;
  * Medium = warning in the report, Low / Informational = information.
No CVE or CVSS value is invented: only values delivered by a scanner are copied.
"""
import argparse
import glob
import html
import json
import os
import re
import sys
import datetime

SEV_ORDER = ["Critical", "High", "Medium", "Low", "Informational"]
scanners = []   # {name, kind, status: PASSED|FAILED|INCOMPLETE, detail}
findings = []   # {id, source, severity, classification, title, location, description, cwe, owasp, cvss, cve, status, retest}


def sev_from_score(score):
    try:
        s = float(score)
    except (TypeError, ValueError):
        return None
    return "Critical" if s >= 9 else "High" if s >= 7 else "Medium" if s >= 4 else "Low" if s > 0 else "Informational"


def load_json(path):
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return None


def first(pattern):
    hits = sorted(glob.glob(pattern, recursive=True))
    return hits[0] if hits else None


def scanner(name, kind, ran, detail="", required=True):
    scanners.append({"name": name, "kind": kind, "ran": ran, "detail": detail, "required": required})


def add(source, severity, title, location="", description="", cwe="", owasp="", cvss="", cve="", classification="potential", status="open", retest=""):
    findings.append({"id": "F-%03d" % (len(findings) + 1), "source": source, "severity": severity, "classification": classification,
                     "title": title, "location": location, "description": description, "cwe": cwe, "owasp": owasp, "cvss": cvss, "cve": cve,
                     "status": status, "retest": retest})


def job_ok(jobs, name):
    return jobs.get(name, "missing") == "success"


def ingest_semgrep(root, jobs):
    p = first(os.path.join(root, "**/semgrep.json"))
    data = load_json(p) if p else None
    if not job_ok(jobs, "semgrep") or data is None or "results" not in data:
        scanner("Semgrep (SAST)", "SAST", False, "job result: %s; output %s" % (jobs.get("semgrep", "missing"), "unreadable" if p else "missing"))
        return
    errs = [e for e in data.get("errors", []) if e.get("level") == "error"]
    scanner("Semgrep (SAST)", "SAST", True, "%d results, %d scanner errors (partial parse errors in files are listed in the artifact)" % (len(data["results"]), len(errs)))
    for r in data["results"]:
        ex = r.get("extra", {})
        sev = {"ERROR": "High", "WARNING": "Medium", "INFO": "Low"}.get(ex.get("severity"), "Low")
        meta = ex.get("metadata", {})
        cwe = meta.get("cwe", "")
        cwe = ", ".join(cwe) if isinstance(cwe, list) else str(cwe)
        owasp = meta.get("owasp", "")
        owasp = ", ".join(owasp) if isinstance(owasp, list) else str(owasp)
        add("semgrep:" + r.get("check_id", "?"), sev, r.get("check_id", "?").split(".")[-1], "%s:%s" % (r.get("path"), r.get("start", {}).get("line")),
            (ex.get("message") or "")[:400], cwe[:120], owasp[:120])


def ingest_codeql(root, jobs):
    files = sorted(glob.glob(os.path.join(root, "**/*.sarif"), recursive=True))
    cq = [j for j in jobs if j.startswith("codeql")]
    ok = bool(files) and all(jobs[j] == "success" for j in cq) and cq
    if not ok:
        scanner("CodeQL (SAST)", "SAST", False, "job result: %s; SARIF files: %d" % (", ".join("%s=%s" % (j, jobs[j]) for j in cq) or "missing", len(files)))
        return
    n = 0
    for fpath in files:
        data = load_json(fpath)
        if not data:
            scanner("CodeQL (SAST)", "SAST", False, "unreadable SARIF " + os.path.basename(fpath))
            return
        for run in data.get("runs", []):
            rules = {r["id"]: r for r in run.get("tool", {}).get("driver", {}).get("rules", []) if "id" in r}
            for res in run.get("results", []):
                rule = rules.get(res.get("ruleId"), {})
                props = rule.get("properties", {})
                sev = sev_from_score(props.get("security-severity")) or {"error": "High", "warning": "Medium", "note": "Low"}.get(res.get("level"), "Low")
                tags = props.get("tags", [])
                cwe = ", ".join(t.split("/")[-1].upper() for t in tags if "cwe" in t)
                loc = ""
                if res.get("locations"):
                    pl = res["locations"][0].get("physicalLocation", {})
                    loc = "%s:%s" % (pl.get("artifactLocation", {}).get("uri"), pl.get("region", {}).get("startLine"))
                add("codeql:" + str(res.get("ruleId")), sev, rule.get("name") or str(res.get("ruleId")), loc, (res.get("message", {}).get("text") or "")[:400], cwe)
                n += 1
    scanner("CodeQL (SAST)", "SAST", True, "%d results in %d SARIF files" % (n, len(files)))


def ingest_osv(root, jobs):
    p = first(os.path.join(root, "**/osv.json"))
    data = load_json(p) if p else None
    if not job_ok(jobs, "dependencies") or data is None:
        scanner("OSV-Scanner (dependencies)", "SCA", False, "job result: %s; output %s" % (jobs.get("dependencies", "missing"), "unreadable" if p else "missing"))
        return
    n = 0
    for res in data.get("results", []) or []:
        src = res.get("source", {}).get("path", "?")
        for pkg in res.get("packages", []):
            info = pkg.get("package", {})
            max_sev = {}
            for g in pkg.get("groups", []):
                for i in g.get("ids", []):
                    max_sev[i] = g.get("max_severity")
            for v in pkg.get("vulnerabilities", []):
                score = max_sev.get(v.get("id"))
                sev = sev_from_score(score) or {"CRITICAL": "Critical", "HIGH": "High", "MODERATE": "Medium", "MEDIUM": "Medium", "LOW": "Low"}.get(
                    str(v.get("database_specific", {}).get("severity", "")).upper(), "Medium")
                cves = [a for a in v.get("aliases", []) if a.startswith("CVE-")]
                add("osv-scanner", sev, "%s %s: %s" % (info.get("name"), info.get("version"), v.get("id")), src, (v.get("summary") or "")[:300],
                    cve=", ".join(cves), cvss=str(score) if score else "", classification="confirmed")
                n += 1
    scanner("OSV-Scanner (dependencies)", "SCA", True, "%d vulnerable package advisories" % n)


def ingest_npm(root, jobs):
    for p in sorted(glob.glob(os.path.join(root, "**/npm-audit-*.json"), recursive=True)):
        data = load_json(p)
        name = os.path.basename(p)[len("npm-audit-"):-5]
        if data is None or "vulnerabilities" not in data:
            scanner("npm audit (%s)" % name, "SCA", False, "unreadable output")
            continue
        n = 0
        for pkg, v in data["vulnerabilities"].items():
            sev = {"critical": "Critical", "high": "High", "moderate": "Medium", "low": "Low", "info": "Informational"}.get(v.get("severity"), "Medium")
            add("npm-audit", sev, "%s (%s)" % (pkg, name), name, "npm advisory; fix available: %s" % v.get("fixAvailable"), classification="confirmed")
            n += 1
        scanner("npm audit (%s)" % name, "SCA", True, "%d vulnerable packages" % n)
    if not glob.glob(os.path.join(root, "**/npm-audit-*.json"), recursive=True):
        scanner("npm audit", "SCA", False, "no output found")


def ingest_nuget(root, jobs):
    p = first(os.path.join(root, "**/nuget-vulnerable.log"))
    if not p or not job_ok(jobs, "dependencies"):
        scanner("dotnet list package --vulnerable", "SCA", False, "output missing")
        return
    text = open(p, encoding="utf-8", errors="replace").read()
    if "has no vulnerable packages" not in text and "following vulnerable packages" not in text:
        scanner("dotnet list package --vulnerable", "SCA", False, "output did not contain a recognizable result (restore failure?)")
        return
    n = 0
    for line in text.splitlines():
        m = re.match(r"\s*>\s+(\S+)\s+\S+\s+(\S+)\s+(Critical|High|Moderate|Low)\s+(\S+)", line)
        if m:
            add("dotnet-vulnerable", {"Moderate": "Medium"}.get(m.group(3), m.group(3)), "%s %s" % (m.group(1), m.group(2)), "NuGet", "Advisory " + m.group(4), classification="confirmed")
            n += 1
    scanner("dotnet list package --vulnerable", "SCA", True, "%d vulnerable packages" % n)


def ingest_gitleaks(root, jobs):
    p = first(os.path.join(root, "**/gitleaks.json"))
    data = load_json(p) if p else None
    if not job_ok(jobs, "secrets") or not isinstance(data, list):
        scanner("Gitleaks (secrets)", "Secrets", False, "job result: %s; output %s" % (jobs.get("secrets", "missing"), "unreadable" if p else "missing"))
        return
    scanner("Gitleaks (secrets)", "Secrets", True, "%d findings (values redacted)" % len(data))
    for r in data:
        add("gitleaks:" + str(r.get("RuleID")), "High", "Possible secret: %s" % r.get("RuleID"), "%s:%s (commit %s)" % (r.get("File"), r.get("StartLine"), str(r.get("Commit", ""))[:8]),
            "A value matching a secret pattern was committed. Rotate it if it is real, then remove it from the tree.", cwe="CWE-798", owasp="A07:2021")


def random_digits(instances, checked):
    """True when zap_hook.py found the evidence of every instance of the PII alert inside a random trace id only. Anything unchecked stays a finding."""
    found = {}
    for c in checked or []:
        key = (c["url"], c["evidence"])
        found[key] = found.get(key, True) and c["onlyInTraceId"] is True
    return bool(instances) and all(found.get((i.get("uri"), i.get("evidence")), False) for i in instances)


def ingest_zap(root, jobs):
    for fname, label, note in (("zap.json", "OWASP ZAP baseline (DAST)", "passive baseline of the unauthenticated surface"),
                               ("zap-auth.json", "OWASP ZAP API scan (authenticated, active)", "active scan of the OpenAPI operations as a plain user with an API token")):
        p = first(os.path.join(root, "**/" + fname))
        data = load_json(p) if p else None
        if data is None or not job_ok(jobs, "dast"):
            scanner(label, "DAST", False, "job result: %s; output %s" % (jobs.get("dast", "missing"), "unreadable" if p else "missing"))
            continue
        n = 0
        pii = load_json(os.path.join(os.path.dirname(p), "zap-pii.json")) if fname == "zap-auth.json" else None
        for site in data.get("site", []):
            for al in site.get("alerts", []):
                sev = {"3": "High", "2": "Medium", "1": "Low", "0": "Informational"}.get(str(al.get("riskcode")), "Low")
                cwe = "CWE-%s" % al["cweid"] if al.get("cweid") not in (None, "", "-1", "0") else ""
                inst = al.get("instances", [])
                add("zap:" + str(al.get("pluginid")), sev, al.get("name", "?"), (inst[0].get("uri") if inst else "") or "", (re.sub("<[^>]+>", "", al.get("desc", ""))[:200] + ((" Evidence: " + str(inst[0].get("evidence"))[:80]) if inst and inst[0].get("evidence") else "")), cwe,
                    classification="confirmed" if str(al.get("confidence")) in ("3", "2") and sev in ("High", "Medium") else "potential")
                n += 1
                if str(al.get("pluginid")) == "10062" and random_digits(inst, pii):
                    findings[-1]["classification"] = "false-positive"
                    findings[-1]["status"] = ("triaged: zap_hook.py read the answer of every place: the digits are part of the random traceId of an error "
                                              "(they pass the Luhn check of card numbers by chance) and appear nowhere else in the answer.")
        scanner(label, "DAST", True, "%d alerts (%s)" % (n, note))


def ingest_pentest(root, jobs):
    p = first(os.path.join(root, "**/pentest.json"))
    data = load_json(p) if p else None
    if data is None or not job_ok(jobs, "dast"):
        scanner("Automated penetration tests (tools/security/pentest.py)", "API/SMTP tests", False, "job result: %s; output %s" % (jobs.get("dast", "missing"), "unreadable" if p else "missing"))
        return [], False
    res = data.get("results", [])
    errors = [r for r in res if r["status"] == "ERROR"]
    scanner("Automated penetration tests (tools/security/pentest.py)", "API/SMTP tests", not errors and len(res) > 0,
            "%d checks, %d passed, %d failed, %d errors" % (len(res), sum(r["status"] == "PASS" for r in res), sum(r["status"] == "FAIL" for r in res), len(errors)))
    for r in res:
        if r["status"] == "FAIL":
            add("pentest:" + r["id"], r["severity"], r["name"], "live test instance", r["evidence"], r.get("cwe", ""), r.get("owasp", ""), classification="confirmed")
    return res, True


def ingest_trivy(root, jobs):
    p = first(os.path.join(root, "**/trivy.json"))
    data = load_json(p) if p else None
    if data is None or not job_ok(jobs, "trivy"):
        scanner("Trivy (Dockerfile / config)", "Container", False, "job result: %s; output %s" % (jobs.get("trivy", "missing"), "unreadable" if p else "missing"))
        return
    n = 0
    for res in data.get("Results", []) or []:
        for m in res.get("Misconfigurations", []) or []:
            sev = {"CRITICAL": "Critical", "HIGH": "High", "MEDIUM": "Medium", "LOW": "Low"}.get(m.get("Severity"), "Low")
            add("trivy:" + str(m.get("ID")), sev, m.get("Title", "?"), res.get("Target", ""), (m.get("Message") or "")[:300])
            n += 1
    scanner("Trivy (Dockerfile / config)", "Container", True, "%d misconfigurations (image build not scanned)" % n)


def ingest_container(jobs):
    ok = job_ok(jobs, "container")
    scanner("Container smoke test (non-root, ports, data volume)", "Container", ok, "job result: %s" % jobs.get("container", "missing"))
    if jobs.get("container") == "failure":
        add("container-smoke", "High", "The Linux image failed the unprivileged-user smoke test", "Dockerfile.linux", "See the container job log.", cwe="CWE-250", owasp="A05:2021", classification="confirmed")


def apply_triage(path):
    t = load_json(path) if path and os.path.exists(path) else None
    if not t:
        return
    for f in findings:
        for rule in t.get("false_positives", []):
            if (rule["source"] == f["source"] or rule["source"] == "*") and (not rule.get("location_contains") or rule["location_contains"] in f["location"]) \
                    and (not rule.get("title") or rule["title"] == f["title"]) \
                    and (not rule.get("description_contains") or rule["description_contains"] in f["description"]):
                f["classification"] = rule.get("classification", "false-positive")
                f["status"] = ("triaged: " if f["classification"] == "false-positive" else "accepted, owner to confirm: ") + rule["reason"]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--artifacts", required=True)
    ap.add_argument("--jobs", required=True, help="JSON object job name -> result")
    ap.add_argument("--audit", required=True, help="manual audit findings JSON")
    ap.add_argument("--triage", default="")
    ap.add_argument("--out", required=True)
    ap.add_argument("--meta", default="{}")
    a = ap.parse_args()
    jobs = json.loads(a.jobs)
    root = a.artifacts

    ingest_codeql(root, jobs)
    ingest_semgrep(root, jobs)
    ingest_osv(root, jobs)
    ingest_npm(root, jobs)
    ingest_nuget(root, jobs)
    ingest_gitleaks(root, jobs)
    ingest_zap(root, jobs)
    pentest, _ = ingest_pentest(root, jobs)
    ingest_trivy(root, jobs)
    ingest_container(jobs)
    apply_triage(a.triage)

    audit = load_json(a.audit) or {"findings": []}
    for f in audit["findings"]:
        findings.append(dict(f, source="manual-review", id=f["id"]))

    active = [f for f in findings if f["classification"] not in ("false-positive", "accepted-risk") and not str(f["status"]).startswith("fixed")]
    counts = {s: sum(1 for f in active if f["severity"] == s) for s in SEV_ORDER}
    gate_fail = [f for f in active if f["severity"] in ("Critical", "High")]
    incomplete = [s for s in scanners if not s["ran"] and s["required"]]
    status = "FAILED" if gate_fail else "INCOMPLETE" if incomplete else "PASSED"
    meta = json.loads(a.meta)
    report = {"generated": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "meta": meta, "status": status, "counts_open": counts,
              "scanners": [dict(s, status="PASSED" if s["ran"] else "INCOMPLETE") for s in scanners], "findings": findings, "pentest": pentest,
              "gate": {"failing_findings": [f["id"] for f in gate_fail], "incomplete_scanners": [s["name"] for s in incomplete]}}
    os.makedirs(a.out, exist_ok=True)
    with open(os.path.join(a.out, "security-report.json"), "w", encoding="utf-8") as fh:
        json.dump(report, fh, indent=2)
    with open(os.path.join(a.out, "security-report.md"), "w", encoding="utf-8") as fh:
        fh.write(render_md(report))
    with open(os.path.join(a.out, "security-report.html"), "w", encoding="utf-8") as fh:
        fh.write(render_html(report))
    print("Security report status:", status, counts)
    for f in gate_fail:
        print("GATE:", f["severity"], f["source"], f["title"], f["location"])
        if "Evidence:" in f.get("description", ""):
            # The scanner's own matched string (test data only), so a false positive can be judged from the log.
            print("  evidence:", f["description"].split("Evidence:", 1)[1].strip())
    for s in incomplete:
        print("INCOMPLETE:", s["name"], "-", s["detail"])
    return 1 if gate_fail else 2 if incomplete else 0


def md_cell(x):
    return str(x).replace("|", "\\|").replace("\n", " ")


def render_md(r):
    L = ["# Security report", "", "Generated: %s  " % r["generated"], "Commit: `%s`, event: %s  " % (r["meta"].get("sha", "?"), r["meta"].get("event", "?")),
         "**Overall result: %s**" % r["status"], ""]
    L += ["## Open findings by severity", "", "| " + " | ".join(SEV_ORDER) + " |", "|" + "---|" * len(SEV_ORDER), "| " + " | ".join(str(r["counts_open"][s]) for s in SEV_ORDER) + " |", ""]
    L += ["## Scanners", "", "| Scanner | Kind | Result | Detail |", "|---|---|---|---|"]
    for s in r["scanners"]:
        L.append("| %s | %s | %s | %s |" % (md_cell(s["name"]), s["kind"], s["status"], md_cell(s["detail"])))
    for cls, title in (("confirmed", "Confirmed vulnerabilities"), ("potential", "Potential findings (static analysis, not dynamically verified)"), ("accepted-risk", "Accepted risks (documented, need the owner's confirmation)"), ("false-positive", "False positives (triaged)")):
        items = [f for f in r["findings"] if f["classification"] == cls]
        L += ["", "## %s (%d)" % (title, len(items)), ""]
        if not items:
            L.append("None.")
            continue
        L += ["| ID | Severity | Title | Location | CWE | OWASP | CVE / CVSS | Status | Retest |", "|---|---|---|---|---|---|---|---|---|"]
        for f in sorted(items, key=lambda x: SEV_ORDER.index(x["severity"])):
            L.append("| %s | %s | %s | %s | %s | %s | %s | %s | %s |" % tuple(md_cell(x) for x in (f["id"], f["severity"], f["title"], f["location"], f["cwe"], f["owasp"], (f["cve"] + " " + f["cvss"]).strip(), f["status"], f["retest"])))
    if r["pentest"]:
        L += ["", "## Automated API / SMTP test results", "", "| Check | Category | Result | Evidence |", "|---|---|---|---|"]
        for t in r["pentest"]:
            L.append("| %s | %s | %s | %s |" % (md_cell(t["name"]), t["category"], t["status"], md_cell(t["evidence"])[:120]))
    L += ["", "## Recommendations", "", "- Treat every INCOMPLETE scanner as unverified: re-run the workflow before relying on the result.",
          "- Review potential findings; triage real false positives in `tools/security/triage.json` with a written reason.",
          "- The ZAP baseline is passive and unauthenticated; authenticated coverage comes from `tools/security/pentest.py`.", ""]
    return "\n".join(L)


def render_html(r):
    e = html.escape
    colors = {"Critical": "#8b0000", "High": "#c0392b", "Medium": "#d68910", "Low": "#2471a3", "Informational": "#707b7c"}
    st_color = {"PASSED": "#1e8449", "FAILED": "#c0392b", "INCOMPLETE": "#d68910", "PASS": "#1e8449", "FAIL": "#c0392b", "ERROR": "#d68910"}
    h = ["<!DOCTYPE html><html lang='en'><head><meta charset='utf-8'><title>Security report</title><style>",
         "body{font:14px/1.45 system-ui,sans-serif;margin:24px;color:#1b2631}table{border-collapse:collapse;width:100%;margin:8px 0 24px}",
         "th,td{border:1px solid #d5d8dc;padding:5px 8px;text-align:left;vertical-align:top}th{background:#f4f6f7}.b{color:#fff;padding:1px 8px;border-radius:9px;font-size:12px}",
         ".c{display:inline-block;min-width:110px;margin:0 8px 8px 0;padding:10px;border-radius:6px;color:#fff;text-align:center}.c b{font-size:24px;display:block}</style></head><body>",
         "<h1>Security report</h1><p>Generated %s &middot; commit <code>%s</code> &middot; event %s</p>" % (e(r["generated"]), e(str(r["meta"].get("sha", "?"))), e(str(r["meta"].get("event", "?")))),
         "<h2>Overall result: <span class='b' style='background:%s'>%s</span></h2>" % (st_color[r["status"]], r["status"])]
    for s in SEV_ORDER:
        h.append("<div class='c' style='background:%s'><b>%d</b>%s (open)</div>" % (colors[s], r["counts_open"][s], s))
    h.append("<h2>Scanners</h2><table><tr><th>Scanner</th><th>Kind</th><th>Result</th><th>Detail</th></tr>")
    for s in r["scanners"]:
        h.append("<tr><td>%s</td><td>%s</td><td><span class='b' style='background:%s'>%s</span></td><td>%s</td></tr>" % (e(s["name"]), e(s["kind"]), st_color[s["status"]], s["status"], e(s["detail"])))
    h.append("</table>")
    for cls, title in (("confirmed", "Confirmed vulnerabilities"), ("potential", "Potential findings (static analysis, not dynamically verified)"), ("accepted-risk", "Accepted risks (documented, need the owner's confirmation)"), ("false-positive", "False positives (triaged)")):
        items = [f for f in r["findings"] if f["classification"] == cls]
        h.append("<h2>%s (%d)</h2>" % (e(title), len(items)))
        if not items:
            h.append("<p>None.</p>")
            continue
        h.append("<table><tr><th>ID</th><th>Severity</th><th>Title</th><th>Location</th><th>CWE / OWASP</th><th>CVE / CVSS</th><th>Description</th><th>Status</th><th>Retest</th></tr>")
        for f in sorted(items, key=lambda x: SEV_ORDER.index(x["severity"])):
            h.append("<tr><td>%s</td><td><span class='b' style='background:%s'>%s</span></td><td>%s</td><td>%s</td><td>%s<br>%s</td><td>%s %s</td><td>%s</td><td>%s</td><td>%s</td></tr>" % tuple(
                e(str(x)) if i != 1 else x for i, x in enumerate((f["id"], colors[f["severity"]], f["severity"], f["title"], f["location"], f["cwe"], f["owasp"], f["cve"], f["cvss"], f["description"], f["status"], f["retest"]))))
        h.append("</table>")
    if r["pentest"]:
        h.append("<h2>Automated API / SMTP test results</h2><table><tr><th>Check</th><th>Category</th><th>Result</th><th>Evidence</th></tr>")
        for t in r["pentest"]:
            h.append("<tr><td>%s</td><td>%s</td><td><span class='b' style='background:%s'>%s</span></td><td>%s</td></tr>" % (e(t["name"]), e(t["category"]), st_color[t["status"]], t["status"], e(t["evidence"][:200])))
        h.append("</table>")
    h.append("<h2>Recommendations</h2><ul><li>An INCOMPLETE scanner means the tree was <b>not</b> verified; re-run before relying on the result.</li>"
             "<li>Review potential findings and triage real false positives in <code>tools/security/triage.json</code> with a reason.</li>"
             "<li>The ZAP baseline is passive and unauthenticated; authenticated coverage comes from <code>tools/security/pentest.py</code>.</li></ul></body></html>")
    return "".join(h)


if __name__ == "__main__":
    sys.exit(main())
