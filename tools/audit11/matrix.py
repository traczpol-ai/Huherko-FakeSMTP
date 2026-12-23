#!/usr/bin/env python3
"""Stage 11 coverage matrix: positive, negative, boundary and regression tests per feature.

    python3 tools/audit11/matrix.py [--out out] [--strict]

The features are those of tools/qa/features.py plus every HTTP operation of the OpenAPI document. The tests are read from
their source: pytest functions linked with @pytest.mark.covers, xUnit methods of the classes that features.py names, and the
Pester, custom action and desktop tests that run on Windows.
The kind of a test is taken from what its source checks (see NEGATIVE and BOUNDARY below), so it is a statement about
what the test looks at, not about whether it passed: results come from the workflow runs. A missing kind is printed as a
gap and never filled in by hand. "Regression" means a test that names a fixed defect (S11-001, QA-010, SA-003, ...).
"""
import argparse
import ast
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "qa"))
import features as qa  # noqa: E402

KINDS = ("positive", "negative", "boundary", "regression")
NEGATIVE = re.compile(
    r"reject|refus|invalid|denie|deny|forbid|unknown|wrong|\bbad|_bad|cannot|unauthor|malformed|damaged|not_?found|anonym|foreign|blocked|violation"
    r"|without_|_no_|missing|fails?\b|Throw|BadRequest|Conflict|\b(?:400|401|403|404|409|413|415|422|429|503|535|550|552|554)\b|-ERR|\bNO \b|expired|revoked|disabled",
    re.I)
BOUNDARY = re.compile(
    r"limit|\bmax|_max|Max[A-Z]|minim|empty|\blong|_long|large|huge|concurren|parallel|thousand|\bzero|exact|unicode|zażółć|page_?size|overflow|truncat|duplicate|repeat"
    r"|twice|timeout|idle|chunk|batch|nested|depth|\bnull\b|0x|\b(?:255|256|1000|1024|4096|65535|65536)\b|\* ?\d{3,}|single|parametrize|InlineData",
    re.I)
DEFECT = re.compile(r"\b(?:S11|QA|SA|R[345]|S8|A6|R\d)-\d{2,3}\b|\bqa0\d\d\b|\bO[1-8]\b|issue #\d+|regress", re.I)

# Endpoints that the OpenAPI document leaves out on purpose.
OUTSIDE_OPENAPI = {"GET /setup", "POST /setup", "POST /csp-report"}


def norm(op):
    method, _, path = op.partition(" ")
    return method.upper() + " " + re.sub(r"\{[^}]*\}", "{}", path).rstrip("/").lower()


def kinds_of(name, source):
    text = name + "\n" + source
    found = set()
    if NEGATIVE.search(text):
        found.add("negative")
    if BOUNDARY.search(text):
        found.add("boundary")
    if DEFECT.search(text):
        found.add("regression")
    # A test whose name announces only a refusal is not counted as proof that the feature works.
    if not re.search(r"reject|refus|denied|forbidden|_is_4\d\d|invalid|IsRejected|IsRefused|IsABadRequest|Throws", name, re.I):
        found.add("positive")
    return found


def pytest_tests():
    for file in sorted([*(ROOT / "tools/qa").rglob("test_*.py"), *(ROOT / "tools/stage8").glob("test_*.py")]):
        text = file.read_text(encoding="utf-8")
        for node in ast.walk(ast.parse(text)):
            if not isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)) or not node.name.startswith("test"):
                continue
            covers, marks = [], []
            for d in node.decorator_list:
                marks.append(ast.get_source_segment(text, d) or "")
                if isinstance(d, ast.Call) and ast.unparse(d.func).endswith("mark.covers"):
                    covers += [a.value for a in d.args if isinstance(a, ast.Constant)]
            source = "\n".join(m for m in marks if "covers" not in m) + "\n" + (ast.get_source_segment(text, node) or "")
            yield {"id": f"{file.relative_to(ROOT).as_posix()}::{node.name}", "covers": covers, "kinds": kinds_of(node.name, source)}


XUNIT_METHOD = re.compile(r"\[(?:\w+\()?(?:Fact|Theory|SkippableFact|SkipInDocker\w*)\b")


def xunit_tests():
    for folder in ("Huherko.FakeSmtp.Tests", "smtpserver/Rnwood.SmtpServer.Tests"):
        for file in sorted((ROOT / folder).rglob("*.cs")):
            if {"bin", "obj"} & set(file.parts):
                continue
            yield from xunit_file(file)


def xunit_file(file):
    text = file.read_text(encoding="utf-8-sig")
    space = re.search(r"^\s*namespace\s+([\w.]+)", text, re.M)
    starts = [m.start() for m in XUNIT_METHOD.finditer(text)]
    classes = [(m.start(), m.group(1), text[max(0, m.start() - 900):m.start()].rpartition("}")[2])
               for m in re.finditer(r"\bclass\s+(\w+)", text)]
    for start, end in zip(starts, [*starts[1:], len(text)]):
        name = re.search(r"\b(?:Task|void|ValueTask)\s+(\w+)\s*\(", text[start:end])
        outer = [c for c in classes if c[0] < start]
        public = [c for c in outer if re.search(r"public\s+(?:\w+\s+)*$", text[max(0, c[0] - 40):c[0]])] or outer
        if not name or not public:
            continue
        cls = public[-1]
        body = text[start:end]
        full = f"{space.group(1) if space else ''}.{cls[1]}.{name.group(1)}"
        # The class comment carries the defect number of the whole class.
        extra = " ".join(DEFECT.findall(cls[2])) and "regression"
        kinds = kinds_of(name.group(1), body)
        if extra:
            kinds.add("regression")
        yield {"id": full, "kinds": kinds}


# Installer and desktop tests run only on Windows (fork-windows-package.yml, audit-stage11.yml). The Pester names are Polish.
WINDOWS = {"WIN.service_msi": ("deploy/windows/tests/*.Tests.ps1", "deploy/windows/msi/CustomActions.Tests/*.cs"),
           "WIN.desktop_app": ("Huherko.FakeSmtp.Desktop.Tests/*.cs",),
           "CLI.diagnostics_export": ("tools/diagnostics/tests/*.Tests.ps1",)}
PL_NEGATIVE = re.compile(r"odrzuc|odmaw|odmów|błąd|błęd|złe|złym|niepoprawn|uszkodz|nieznan|zgłasza|nie wywołuje|Should -Throw", re.I)
PL_BOUNDARY = re.compile(r"pust|brak|-ForEach|duplikat|ponown|naraz|domyślny katalog|\$null", re.I)
PL_REFUSAL = re.compile(r"^\W*(?:\S+\s+)?(?:odrzuca|odmawia|zgłasza)", re.I)


def pester_tests(file):
    text = file.read_text(encoding="utf-8-sig")
    starts = [m for m in re.finditer(r"^\s*It\s+'((?:[^']|'')+)'", text, re.M)]
    for m, end in zip(starts, [*(n.start() for n in starts[1:]), len(text)]):
        name, body = m.group(1), text[m.start():end]
        kinds = {k for k, rx in (("negative", PL_NEGATIVE), ("boundary", PL_BOUNDARY), ("regression", DEFECT)) if rx.search(body)}
        if not PL_REFUSAL.search(name):
            kinds.add("positive")
        yield {"id": f"{file.name}::{name}", "kinds": kinds}


def windows_tests():
    """feature id -> tests; the xUnit files are read like the others."""
    out = {}
    for fid, patterns in WINDOWS.items():
        for file in sorted(f for p in patterns for f in ROOT.glob(p)):
            out.setdefault(fid, []).extend(pester_tests(file) if file.suffix == ".ps1" else xunit_file(file))
    return out


def build():
    openapi = json.loads((ROOT / "tools/qa/inventory/openapi.json").read_text(encoding="utf-8"))
    ops = [f"{m.upper()} {p}" for p, methods in openapi["paths"].items() for m in methods if m in ("get", "post", "put", "delete", "patch")]
    py, xu, win = list(pytest_tests()), list(xunit_tests()), windows_tests()
    by_feature = {}
    for t in py:
        for c in t["covers"]:
            by_feature.setdefault(norm(c) if " /" in c else c, []).append(t)
    rows = []
    for fid, area, name, _evidence, fragments in qa.FEATURES:
        tests = by_feature.get(fid, []) + win.get(fid, []) + [t for t in xu if any(f.strip(".").lower() in t["id"].lower() for f in fragments)]
        rows.append((fid, area, name, tests))
    # The sweeps call every operation of the live document, so each operation has their tests as well (read from their code:
    # the anonymous one leaves out the public operations, the boundary one only the sign-out).
    from_sweeps = {k: [t["id"] for t in by_feature.get(k, [])] for k in ("API.sweep.anonymous", "API.sweep.user_role", "API.sweep.boundary")}
    public = {norm(o) for o in re.findall(r'"([A-Z]+ /api/[^"]+)"', (ROOT / "tools/qa/tests/test_api_sweep.py").read_text(encoding="utf-8").split("PUBLIC = ")[1].split("}\n")[0])}
    known = {f[0] for f in qa.FEATURES}
    for op in ops:
        rows.append((op, "HTTP API", op, by_feature.get(norm(op), [])))
    unknown = sorted(c for c in by_feature if c not in known and not c.startswith("BUG.") and c not in {norm(o) for o in ops} | OUTSIDE_OPENAPI)
    out = []
    for fid, area, name, tests in rows:
        cell = {k: sorted({t["id"] for t in tests if k in t["kinds"]}) for k in KINDS}
        if area == "HTTP API":
            if norm(fid) not in public:
                cell["negative"] = sorted({*cell["negative"], *from_sweeps["API.sweep.anonymous"], *(from_sweeps["API.sweep.user_role"] if "/admin/" in fid else [])})
            if fid != "POST /api/account/logout":
                cell["boundary"] = sorted({*cell["boundary"], *from_sweeps["API.sweep.boundary"]})
        out.append({"id": fid, "area": area, "name": name, "tests": len({t["id"] for t in tests}), **cell})
    return {"features": out, "unknown_covers": unknown, "pytest_tests": len(py), "xunit_tests": len(xu), "windows_tests": sum(map(len, win.values()))}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="out")
    ap.add_argument("--strict", action="store_true", help="exit 1 when a gap is not listed in accepted-gaps.json")
    a = ap.parse_args()
    data = build()
    accepted = json.loads((Path(__file__).parent / "accepted-gaps.json").read_text(encoding="utf-8"))
    gaps = {r["id"]: [k for k in KINDS[:3] if not r[k]] for r in data["features"]}
    gaps = {k: v for k, v in gaps.items() if v}
    data["gaps"] = gaps
    new = {k: [x for x in v if x not in accepted.get(k, {}).get("kinds", [])] for k, v in gaps.items()}
    new = {k: v for k, v in new.items() if v}
    stale = sorted(k for k, v in accepted.items() if not set(v["kinds"]) <= set(gaps.get(k, [])))
    data["new_gaps"], data["stale_accepted"] = new, stale
    out = Path(a.out)
    out.mkdir(parents=True, exist_ok=True)
    (out / "matrix.json").write_text(json.dumps(data, indent=1, ensure_ascii=False), encoding="utf-8")
    total = len(data["features"])
    lines = ["# Test matrix (stage 11)", "",
             f"{total} features ({sum(1 for r in data['features'] if r['area'] == 'HTTP API')} of them HTTP operations), "
             f"{data['pytest_tests']} pytest functions and {data['xunit_tests']} xUnit methods and {data['windows_tests']} Windows installer and desktop tests read from the source.", "",
             "Numbers are linked tests per kind. The matrix says which tests exist; whether they passed is in the workflow runs.", "",
             "| Area | Feature | Positive | Negative | Boundary | Regression (names a fixed defect) |", "|---|---|---|---|---|---|"]
    for r in data["features"]:
        cells = " | ".join(str(len(r[k])) if r[k] else ("-" if k == "regression" else "**gap**") for k in KINDS)
        lines.append(f"| {r['area']} | {r['name'] if r['area'] == 'HTTP API' else r['id'] + ': ' + r['name']} | {cells} |")
    if gaps:
        lines += ["", "## Gaps", "", "| Feature | Missing | Reason it is accepted |", "|---|---|---|"]
        lines += [f"| {k} | {', '.join(v)} | {accepted.get(k, {}).get('reason', '**not accepted**')} |" for k, v in gaps.items()]
    (out / "matrix.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
    counts = {k: sum(1 for r in data["features"] if r[k]) for k in KINDS}
    print(f"{total} features; with a test of each kind: {counts}; gaps: {len(gaps)}, new: {len(new)}, stale accepted: {len(stale)}")
    for k, v in new.items():
        print("GAP", k, ", ".join(v))
    for k in stale:
        print("STALE accepted-gaps.json entry (remove it):", k)
    for c in data["unknown_covers"]:
        print("UNKNOWN covers id:", c)
    if a.strict and (new or stale or data["unknown_covers"]):
        sys.exit(1)


if __name__ == "__main__":
    main()
