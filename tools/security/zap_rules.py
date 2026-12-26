#!/usr/bin/env python3
"""Prints the rule file (-c) of the ZAP scans: every ZAP rule with a written reason in triage.json is listed as INFO instead of WARN.
The rule still runs and its alerts stay in the JSON result, so report.py checks each of them against the full triage entry (place and description).
The PII rule is listed as well: zap_hook.py checks its alerts against the answers, and report.py keeps every other one as a High finding."""
import json
import os

rules = {"10062": "PII Disclosure"}
with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "triage.json"), encoding="utf-8") as f:
    for entry in json.load(f)["false_positives"]:
        source, _, rule_id = entry["source"].partition(":")
        if source == "zap":
            rules.setdefault(rule_id, entry["title"])
for rule_id, title in rules.items():
    print(f"{rule_id}\tINFO\t({title})")
