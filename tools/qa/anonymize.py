#!/usr/bin/env python3
"""Anonymisation of test results and reports (stage 10).

Everything that leaves a test run as a result file, report or artifact must not carry personal or environment data:
e-mail addresses, IP addresses, host names and ports of the tested instance, the name of the machine and of the user that ran
the test, home and temp paths, tokens, passwords and the text of mail. Evidence that is not personal stays: GitHub Actions
run ids and links (the evidence the report is built on), counts, timings, SHA-256 digests, commit ids, test names.

  python3 anonymize.py --in-place FILE...     rewrite files (text, markdown, html, csv, json)
  python3 anonymize.py --check FILE...        exit 1 and list findings when something that must not be there is there

As a library: scrub_text(str), scrub_obj(json value), find_leaks(str).
"""
import argparse
import getpass
import json
import os
import re
import socket
import sys
from pathlib import Path

# (name, pattern, replacement). Order matters: URLs and tokens before bare IPs and paths.
_RULES = [
    ("jwt", re.compile(r"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b"), "<token>"),
    ("github-token", re.compile(r"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b|\bgithub_pat_[A-Za-z0-9_]{20,}\b"), "<token>"),
    ("bearer", re.compile(r"(?i)\b(bearer|basic)\s+[A-Za-z0-9._~+/=-]{8,}"), r"\1 <token>"),
    ("secret-assignment", re.compile(r"""(?i)\b((?:api[_-]?)?token|password|passwd|secret|api[_-]?key|authorization|cookie|x-xsrf-token|xsrf-token)(["']?\s*[:=]\s*["']?)(?!<)[^\s"',;)}\]]{3,}"""), r"\1\2<redacted>"),
    ("email", re.compile(r"[A-Za-z0-9._%+'-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+"), "<email>"),
    ("instance-url", re.compile(r"(?i)\bhttps?://(?!(?:www\.)?(?:github\.com|api\.github\.com|githubusercontent\.com|raw\.githubusercontent\.com|owasp\.org|www\.rfc-editor\.org|datatracker\.ietf\.org|tools\.ietf\.org|docs\.github\.com|learn\.microsoft\.com|cwe\.mitre\.org|nvd\.nist\.gov|example\.(?:com|org)|schemas\.microsoft\.com|json-schema\.org|www\.w3\.org|github\.io)\b)[^\s\"'<>)\]]+"), "<instance-url>"),
    ("ipv4-port", re.compile(r"\b(?:\d{1,3}\.){3}\d{1,3}:\d{2,5}\b"), "<host>"),
    ("ipv4", re.compile(r"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])"), "<ip>"),
    ("localhost-port", re.compile(r"(?i)\blocalhost:\d{2,5}\b"), "<host>"),
    ("win-user-path", re.compile(r"(?i)\b[A-Z]:\\Users\\(?!<)[^\\\"'\r\n]+"), r"C:\\Users\\<user>"),
    ("home-path", re.compile(r"(?<![\w.-])/(?:home|Users)/(?!<)[^/\s\"')]+"), "/home/<user>"),
    ("tmp-path", re.compile(r"(?<![\w.-])/tmp/(?!<)[^\s\"')]+"), "/tmp/<tmp>"),
    ("runner-name", re.compile(r"\b(?:runner|fv-az|GitHub Actions)[-_]?\d{2,}[-\w]*\b|\bfv-az\d+-\d+\b"), "<runner>"),
]
# Run-specific values of the machine that is running right now.
_DYNAMIC = [v for v in {socket.gethostname(), os.environ.get("USER", ""), os.environ.get("USERNAME", ""), os.environ.get("COMPUTERNAME", "")}
            if v and len(v) >= 4 and v.lower() not in ("root", "user", "runner", "admin", "localhost")]
try:
    _u = getpass.getuser()
    if len(_u) >= 4 and _u.lower() not in ("root", "user", "runner", "admin"):
        _DYNAMIC.append(_u)
except Exception:  # noqa: BLE001
    pass


def scrub_text(s: str) -> str:
    for _name, pat, rep in _RULES:
        s = pat.sub(rep, s)
    for v in _DYNAMIC:
        s = re.sub(re.escape(v), "<machine>", s, flags=re.I)
    return s


def scrub_obj(o):
    if isinstance(o, str):
        return scrub_text(o)
    if isinstance(o, list):
        return [scrub_obj(x) for x in o]
    if isinstance(o, dict):
        return {k: scrub_obj(v) for k, v in o.items()}
    return o


def find_leaks(s: str) -> list[str]:
    """What scrub_text would still change = something that must not be in the output."""
    out = []
    for name, pat, _rep in _RULES:
        for m in pat.finditer(s):
            out.append(f"{name}: {m.group(0)[:60]}")
    for v in _DYNAMIC:
        if re.search(re.escape(v), s, flags=re.I):
            out.append("machine/user name present")
    return out


def anonymize_file(p: Path) -> None:
    text = p.read_text(encoding="utf-8", errors="replace")
    if p.suffix == ".json":
        try:
            p.write_text(json.dumps(scrub_obj(json.loads(text)), indent=1, ensure_ascii=False), encoding="utf-8")
            return
        except ValueError:
            pass
    p.write_text(scrub_text(text), encoding="utf-8")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("files", nargs="+")
    ap.add_argument("--in-place", action="store_true")
    ap.add_argument("--check", action="store_true")
    a = ap.parse_args()
    bad = 0
    for f in a.files:
        p = Path(f)
        if not p.is_file():
            continue
        if a.in_place:
            anonymize_file(p)
        if a.check:
            leaks = find_leaks(p.read_text(encoding="utf-8", errors="replace"))
            if leaks:
                bad += 1
                print(f"LEAK in {p}: {len(leaks)} finding(s), first: {leaks[:3]}")
    if a.check and not bad:
        print("anonymisation check: no personal or environment data found")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
