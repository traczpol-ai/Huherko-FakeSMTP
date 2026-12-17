#!/usr/bin/env python3
"""Stage 6 inventory: statically enumerates every HTTP endpoint declared in the ASP.NET controllers (verb, route, authorisation attributes),
the backend/frontend modules and the automated tests. Output: JSON used by functional.py (endpoint sweep) and the stage 6 report.
Python 3 standard library only."""
import json, os, re, sys

ROOT = sys.argv[1] if len(sys.argv) > 1 else "."
OUT = sys.argv[2] if len(sys.argv) > 2 else "out/inventory.json"
APP = os.path.join(ROOT, "Huherko.FakeSmtp")
VERB = re.compile(r'\[Http(Get|Post|Put|Delete|Patch)(?:\("([^"]*)"\))?[^\]]*\]')
ROUTE = re.compile(r'\[Route\("([^"]*)"\)\]')
CLASS = re.compile(r'\bclass\s+(\w+)Controller\b')
METHOD = re.compile(r'public\s+(?:async\s+)?[\w<>\[\],.? ]+\s+(\w+)\s*\(')


def parse(path):
    text = open(path, encoding="utf-8-sig").read()
    out = []
    ms = list(re.finditer(r'(?:\n[ \t]*\[[^\n]*)*\n[ \t]*public\s+(?:sealed\s+)?class\s+(\w+Controller)\b[^\n]*', text))
    for i, cm in enumerate(ms):
        cname = cm.group(1)[:-len("Controller")]
        head = cm.group(0)
        base = ROUTE.findall(head)
        base = (base[-1] if base else "").replace("[controller]", cname.lower())
        class_anon = "[AllowAnonymous]" in head
        class_auth = re.findall(r'\[(Authorize[^\]]*)\]', head)
        chunk = text[cm.end(): ms[i + 1].start() if i + 1 < len(ms) else len(text)]
        pending = []
        for ln in chunk.split("\n"):
            s = ln.strip()
            if s.startswith("["):
                pending.append(s)
                continue
            mm = METHOD.search(s)
            if mm and pending:
                joined = " ".join(pending)
                for v in VERB.finditer(joined):
                    sub = v.group(2) or ""
                    r = ROUTE.search(joined)
                    route = r.group(1) if r else sub
                    full = (base + "/" + route).replace("//", "/").strip("/") if not route.startswith("/") else route.strip("/")
                    full = "/" + full.replace("[controller]", cname.lower()).replace("[action]", mm.group(1).lower())
                    out.append({"controller": cname, "action": mm.group(1), "verb": v.group(1).upper(), "route": full,
                                "anonymous": class_anon or "AllowAnonymous" in joined,
                                "authorize": class_auth + re.findall(r'\[(Authorize[^\]]*)\]', joined),
                                "permission_attrs": re.findall(r'\[(Require\w+[^\]]*)\]', joined)})
            if s and not s.startswith("[") and not s.startswith("//"):
                pending = []
    return out


eps = []
cdir = os.path.join(APP, "Controllers")
for f in sorted(os.listdir(cdir)):
    if f.endswith(".cs"):
        eps += parse(os.path.join(cdir, f))


def count(pattern_dir, ext, rx=None):
    n = 0
    for dp, dn, fn in os.walk(pattern_dir):
        dn[:] = [d for d in dn if d not in ("node_modules", "bin", "obj", "wwwroot", "dist")]
        for f in fn:
            if f.endswith(ext) and (rx is None or re.search(rx, open(os.path.join(dp, f), encoding="utf-8", errors="replace").read())):
                n += 1
    return n


modules = {}
for d in sorted(os.listdir(os.path.join(APP, "Server"))):
    p = os.path.join(APP, "Server", d)
    modules["Server/" + d] = count(p, ".cs") if os.path.isdir(p) else 1
tests = {
    "dotnet_test_files": count(os.path.join(ROOT, "Huherko.FakeSmtp.Tests"), ".cs"),
    "dotnet_test_methods": 0,
    "smtpserver_test_files": count(os.path.join(ROOT, "smtpserver"), ".cs", r"\[(Fact|Theory|TestMethod)"),
    "node_tests": count(os.path.join(APP, "ClientApp", "tests"), ".ts"),
}
tdir = os.path.join(ROOT, "Huherko.FakeSmtp.Tests")
for dp, dn, fn in os.walk(tdir):
    dn[:] = [d for d in dn if d not in ("bin", "obj")]
    for f in fn:
        if f.endswith(".cs"):
            tests["dotnet_test_methods"] += len(re.findall(r"\[(?:Fact|Theory)", open(os.path.join(dp, f), encoding="utf-8", errors="replace").read()))
inv = {"endpoints": eps, "backend_modules": modules, "tests": tests,
       "frontend": {"components": count(os.path.join(APP, "ClientApp", "components"), ".vue"), "views": count(os.path.join(APP, "ClientApp"), ".vue"),
                    "hubs": sorted(f for f in os.listdir(os.path.join(APP, "Hubs")) if f.endswith(".cs"))},
       "summary": {"endpoints": len(eps), "anonymous": sum(e["anonymous"] for e in eps), "controllers": len({e["controller"] for e in eps})}}
os.makedirs(os.path.dirname(OUT) or ".", exist_ok=True)
json.dump(inv, open(OUT, "w"), indent=1)
print(json.dumps(inv["summary"]), json.dumps(tests))
for e in eps:
    if e["anonymous"]:
        print("ANON", e["verb"], e["route"])
