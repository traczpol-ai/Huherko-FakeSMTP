"""Self-tests of the check of ZAP's PII alerts: only digits of a random trace id may be put aside, a real number must stay a finding."""
import json
import sys
from pathlib import Path
from types import SimpleNamespace

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "security"))
import report  # noqa: E402
import zap_hook  # noqa: E402

DIGITS = "566360054809003"
TRACE = f'"traceId":"00-a{DIGITS}a{"0" * 15}-7319678b948493f7-02"'
URL = "http://127.0.0.1:5099/api/exports/id"


@pytest.mark.parametrize("header,body,expected", [
    ("HTTP/1.1 400", f'{{"status":400,{TRACE}}}', True),
    ("HTTP/1.1 200", f'{{"text":"card {DIGITS}"}}', False),
    ("HTTP/1.1 400", f'{{"detail":"{DIGITS}",{TRACE}}}', False),
    (f"HTTP/1.1 400\r\nX-Id: {DIGITS}", f"{{{TRACE}}}", False),
    ("HTTP/1.1 400", f'{{"traceId":"{DIGITS}"}}', False),
    ("HTTP/1.1 400", "{}", False),
])
def test_only_digits_of_the_trace_id_are_recognised(header, body, expected):
    assert zap_hook.only_in_trace_id({"responseHeader": header, "responseBody": body}, DIGITS) is expected


def alerts(tmp_path, body, instances=1):
    zap = SimpleNamespace(alert=SimpleNamespace(alerts=lambda: [{"pluginId": "10062", "url": URL, "evidence": DIGITS, "messageId": "1"}, {"pluginId": "2"}]),
                          core=SimpleNamespace(message=lambda _: {"responseHeader": "", "responseBody": body}))
    zap_hook.zap_pre_shutdown(zap, tmp_path / "zap-pii.json")
    inst = [{"uri": URL + "/x" * n, "evidence": DIGITS} for n in range(instances)]
    (tmp_path / "zap-auth.json").write_text(json.dumps({"site": [{"alerts": [{"pluginid": "10062", "riskcode": "3", "confidence": "3", "name": "PII Disclosure", "instances": inst}]}]}))


def classification(tmp_path, monkeypatch):
    monkeypatch.setattr(report, "findings", [])
    monkeypatch.setattr(report, "scanners", [])
    report.ingest_zap(str(tmp_path), {"dast": "success"})
    return [f["classification"] for f in report.findings]


def test_the_report_puts_aside_only_checked_alerts(tmp_path, monkeypatch):
    alerts(tmp_path, f"{{{TRACE}}}")
    assert classification(tmp_path, monkeypatch) == ["false-positive"]
    alerts(tmp_path, f"{{{TRACE}}}", instances=2)  # the second place was not checked
    assert classification(tmp_path, monkeypatch) == ["confirmed"]
    alerts(tmp_path, f'{{"text":"{DIGITS}"}}')
    assert classification(tmp_path, monkeypatch) == ["confirmed"]
    (tmp_path / "zap-pii.json").unlink()
    assert classification(tmp_path, monkeypatch) == ["confirmed"]
