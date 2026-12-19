"""The PowerShell soak script (tools/qa/soak/Invoke-FakeSmtpSoak.ps1) works against a real instance.

A short run (about 70 s) with the script itself: it must send, read, reconcile and report PASS with every acknowledged message
stored exactly once. Skipped (INCOMPLETE, never PASS) where PowerShell 7 is not installed. GitHub-hosted Ubuntu runners have it.
"""
import json
import shutil
import subprocess
from pathlib import Path

import pytest
from harness import Server

pytestmark = pytest.mark.layer("soak-script")
SCRIPT = Path(__file__).resolve().parents[1] / "soak" / "Invoke-FakeSmtpSoak.ps1"


@pytest.mark.covers("TEST.soak_script")
@pytest.mark.skipif(shutil.which("pwsh") is None, reason="INCOMPLETE: PowerShell 7 (pwsh) is not installed")
def test_soak_script_runs_reconciles_and_reports_pass(tmp_path):
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}).start()
    try:
        token = s.admin().create_token("soak", 1)
        out = tmp_path / "out"
        r = subprocess.run(["pwsh", "-NoProfile", "-File", str(SCRIPT), "-BaseUrl", s.base, "-ApiToken", token,
                            "-SmtpPort", str(s.smtp_port), "-DurationHours", "0.02", "-MessagesPerSecond", "3",
                            "-ApiRequestsPerSecond", "5", "-SampleSeconds", "10", "-ProcessName", "", "-OutDir", str(out)],
                           capture_output=True, text=True, timeout=300)
        assert r.returncode == 0, r.stdout[-1500:] + r.stderr[-1500:]
        d = json.loads((out / "soak-results.json").read_text())["summary"]
        assert d["verdict"] == "PASS" and d["smtpAcked"] >= 100, d
        assert d["storedWithRunId"] == d["smtpAcked"] and d["missing"] == 0 and d["duplicates"] == 0 and d["verifiedEveryMessage"], d
        # anonymisation: no address, host name, user name or token in anything the script wrote
        import socket
        from anonymize import find_leaks
        for f in out.iterdir():
            text = f.read_text(encoding="utf-8")
            assert find_leaks(text) == [], (f.name, find_leaks(text)[:3])
            assert token not in text, f.name
            if len(socket.gethostname()) >= 4:
                assert socket.gethostname().lower() not in text.lower(), f.name
            assert "127.0.0.1" not in text and "localhost" not in text.lower(), f.name
        assert d["instance"].startswith("instance-") and d["smtp"].startswith("smtp-") and d["computer"].startswith("machine-")
        # the console output is anonymised too (what the owner pastes into a ticket)
        shown = r.stdout + r.stderr
        assert find_leaks(shown) == [] and token not in shown and "127.0.0.1" not in shown and str(out) not in shown, shown[-800:]
        assert d["apiFailed"] == 0 and (out / "soak-samples.csv").read_text().count("\n") >= 3
    finally:
        s.stop()


@pytest.mark.covers("TEST.soak_script")
@pytest.mark.skipif(shutil.which("pwsh") is None, reason="INCOMPLETE: PowerShell 7 (pwsh) is not installed")
def test_soak_script_errors_show_no_address_path_or_token(tmp_path):
    secret = "tok-0123456789abcdefghij"
    r = subprocess.run(["pwsh", "-NoProfile", "-File", str(SCRIPT), "-BaseUrl", "http://127.0.0.1:9", "-ApiToken", secret,
                        "-SmtpPort", "9", "-DurationHours", "0.01", "-OutDir", str(tmp_path / "o")],
                       capture_output=True, text=True, timeout=120)
    shown = r.stdout + r.stderr
    assert r.returncode == 2, shown
    from anonymize import find_leaks
    assert find_leaks(shown) == [] and secret not in shown and "127.0.0.1" not in shown and str(tmp_path) not in shown and "Invoke-FakeSmtpSoak.ps1" not in shown, shown
