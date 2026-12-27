#!/usr/bin/env python3
"""Stage 11: rules that every workflow and test file has to follow. Reads files only; exits 1 when a rule is broken.

    python3 tools/audit11/workflow_policy.py [--out out/policy.json]

Workflows: actions pinned to a full commit SHA; top-level permissions without write access; no pull_request_target or
workflow_run (they hand secrets to code from a fork); text from an event is never pasted into a script; checkout leaves the
token on disk only in a job that says so and may write (it pushes); an action of this repository is used only after this
repository was checked out in the same job; repository secrets are not used in a workflow that a pull request starts; a workflow
that ci.yml calls has no pull_request or branch trigger of its own (every suite would run twice for each change).
Tests: each test file and test project is started by at least one workflow; no assertion that is always true; no test switched off.
"""
import argparse
import ast
import json
import re
import sys
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parents[2]
WORKFLOWS = ROOT / ".github" / "workflows"
# Text that somebody outside the repository chooses.
UNTRUSTED = re.compile(r"\$\{\{[^}]*github\.(?:event\.(?:issue|pull_request|comment|review|discussion|head_commit|commits|pages)[^}]*\.(?:title|body|message|name|email|ref|label|page_name)\b|head_ref)[^}]*\}\}")
# Existing switched-off tests with the reason; a new one has to be added here in the same change, where a reviewer sees it.
SKIPS_ALLOWED = json.loads((Path(__file__).parent / "accepted-skips.json").read_text(encoding="utf-8"))


def steps(doc):
    for job_name, job in (doc.get("jobs") or {}).items():
        if "uses" in job:
            yield job_name, job, job
        for step in job.get("steps") or []:
            yield job_name, job, step


def check_workflow(name, text):
    doc = yaml.safe_load(text)
    triggers = doc.get("on", doc.get(True))
    triggers = {triggers: None} if isinstance(triggers, str) else dict.fromkeys(triggers) if isinstance(triggers, list) else triggers or {}
    problems = []
    permissions = doc.get("permissions")
    if permissions is None:
        problems.append("no top-level permissions")
    elif permissions == "write-all" or isinstance(permissions, dict) and "write" in permissions.values():
        problems.append("write permission for the whole workflow; give it to the one job that needs it")
    for trigger in ("pull_request_target", "workflow_run"):
        if trigger in triggers:
            problems.append(f"trigger {trigger}")
    checked_out = set()
    for job, job_doc, step in steps(doc):
        uses = step.get("uses", "")
        if uses.startswith("actions/checkout@") and not {"path", "ref", "repository"} & set(step.get("with") or {}):
            checked_out.add(job)
        if uses.startswith("./") and step is not job_doc and job not in checked_out:
            problems.append(f"{job}: {uses} is used before this repository is checked out")
        if uses and not uses.startswith("./") and not re.fullmatch(r"[\w./-]+@[0-9a-f]{40}|docker://[^@]+@sha256:[0-9a-f]{64}", uses):
            problems.append(f"{job}: {uses} is not pinned to a full SHA")
        if uses.startswith("actions/checkout@"):
            keeps = (step.get("with") or {}).get("persist-credentials")
            job_permissions = job_doc.get("permissions")
            pushes = isinstance(job_permissions, dict) and job_permissions.get("contents") == "write"
            if keeps is None or keeps and not pushes:
                problems.append(f"{job}: checkout keeps the token (persist-credentials) in a job that does not push")
        script = step.get("run", "") + "\n" + str((step.get("with") or {}).get("script", ""))
        # Without pipefail the step takes the exit code of tee, so a failed check in front of it looks like a success.
        safe = step.get("shell") == "bash" or "pipefail" in script or "PIPESTATUS" in script
        if not safe and any("| tee" in line and not line.rstrip().endswith("|| true") for line in script.splitlines()):
            problems.append(f"{job}: '| tee' without pipefail hides a failure (use shell: bash)")
        problems += [f"{job}: event text inside a script: {m.group(0)}" for m in UNTRUSTED.finditer(script)]
    if "workflow_call" in triggers:
        pushed = triggers.get("push", {"tags": None}) or {}
        if "pull_request" in triggers or "tags" not in pushed or "branches" in pushed:
            problems.append("called by ci.yml and also started by pull requests or pushes, so it runs twice")
    if {"pull_request", "workflow_call"} & set(triggers):
        problems += [f"secret {s} in a workflow that pull requests start" for s in sorted(set(re.findall(r"secrets\.(\w+)", text)) - {"GITHUB_TOKEN"})]
    return problems


def check_tests(workflow_text):
    problems, skips = [], {}
    for file in [*ROOT.glob("tools/**/test_*.py")]:
        relative = file.relative_to(ROOT).as_posix()
        text = file.read_text(encoding="utf-8")
        folder = file.parent.relative_to(ROOT).as_posix()
        # Named directly, or by its folder ("pytest tools/qa/selftest").
        if file.name not in workflow_text and not re.search(rf"pytest\s+(?:-\S+\s+)*{re.escape(folder)}(?:\s|$)", workflow_text, re.M):
            problems.append(f"{relative} is started by no workflow")
        for node in ast.walk(ast.parse(text)):
            if isinstance(node, ast.Assert):
                always = isinstance(node.test, ast.Constant) and node.test.value
                always = always or isinstance(node.test, ast.BoolOp) and isinstance(node.test.op, ast.Or) and any(isinstance(v, ast.Constant) and v.value for v in node.test.values)
                if always:
                    problems.append(f"{relative}:{node.lineno} asserts something that is always true")
        found = len(re.findall(r"mark\.(?:skip|xfail)\b", text))
        if found:
            skips[relative] = found
    for project in ROOT.glob("**/*Tests.csproj"):
        if {"bin", "obj", "node_modules"} & set(project.parts):
            continue
        if project.stem not in workflow_text and project.parent.relative_to(ROOT).as_posix() not in workflow_text:
            problems.append(f"{project.relative_to(ROOT).as_posix()} is started by no workflow")
        for file in project.parent.rglob("*.cs"):
            if {"bin", "obj"} & set(file.parts):
                continue
            found = len(re.findall(r"\[(?:Fact|Theory)\([^)]*\bSkip\s*=", file.read_text(encoding="utf-8-sig")))
            if found:
                skips[file.relative_to(ROOT).as_posix()] = found
    for file, count in sorted(skips.items()):
        if count > SKIPS_ALLOWED.get(file, {}).get("count", 0):
            problems.append(f"{file}: {count} switched-off tests, {SKIPS_ALLOWED.get(file, {}).get('count', 0)} explained in accepted-skips.json")
    return problems, skips


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out")
    a = ap.parse_args()
    texts = {f.name: f.read_text(encoding="utf-8") for f in sorted(WORKFLOWS.glob("*.y*ml"))}
    result = {name: check_workflow(name, text) for name, text in texts.items()}
    test_problems, skips = check_tests("\n".join(texts.values()))
    result["tests"] = test_problems
    for name, problems in result.items():
        for p in problems:
            print(f"FAIL {name}: {p}")
    total = sum(map(len, result.values()))
    print(f"{len(texts)} workflows checked, {total} problems; switched-off tests with a reason: {sum(skips.values())}")
    if a.out:
        Path(a.out).parent.mkdir(parents=True, exist_ok=True)
        Path(a.out).write_text(json.dumps({"workflows": len(texts), "problems": result, "skips": skips}, indent=1), encoding="utf-8")
    return 1 if total else 0


if __name__ == "__main__":
    sys.exit(main())
