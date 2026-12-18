"""Stage 9: volume (10,000 messages by default, QA_VOLUME=100000 on the dedicated runner) and client compatibility."""
import os
import shutil
import smtplib
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import pytest

from harness import Server, make_message, send

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "perf"))
import smtp_load  # noqa: E402

VOLUME = int(os.environ.get("QA_VOLUME", "10000"))


@pytest.mark.layer("volume")
@pytest.mark.covers("TEST.volume", "GET /api/Messages", "GET /api/Messages/counts", "SMTP.concurrent")
def test_volume_all_accepted_messages_are_stored_and_the_list_stays_interactive():
    s = Server(extra_args=["--maxconnectionsperclient=0"]).start()
    try:
        admin = s.admin()
        conns = 20
        res = smtp_load.run("127.0.0.1", s.smtp_port, conns, VOLUME // conns, 1, admin, run_id="vol")
        assert res["gave_up"] == 0 and res["client_errors"] == 0, res
        assert res["acked"] == VOLUME, res
        assert res["lost"] == 0 and res["duplicates"] == 0 and res["unexpected"] == 0, f"integrity: {res}"
        assert admin.messages()["rowCount"] == VOLUME
        assert admin.get("/api/Messages/counts").status_code == 200
        for params, limit_ms in (({"pageSize": 50}, 500), ({"pageSize": 50, "page": 5}, 500), ({"pageSize": 50, "sortColumn": "subject"}, 1500),
                                 ({"pageSize": 50, "searchTerms": "vol-019-00001"}, 3000)):
            t = time.perf_counter()
            r = admin.get("/api/Messages", params=params)
            ms = (time.perf_counter() - t) * 1000
            assert r.status_code == 200 and r.json()["results"], params
            assert ms < limit_ms * (3 if VOLUME > 20000 else 1), f"{params} took {ms:.0f} ms with {VOLUME} messages"
        s.restart()                      # volume survives a restart
        assert s.admin().messages()["rowCount"] == VOLUME
    finally:
        s.cleanup()


@pytest.fixture(scope="module")
def csrv():
    s = Server().start()
    yield s
    s.cleanup()


@pytest.mark.layer("compat")
@pytest.mark.covers("TEST.compat", "SMTP.receive")
@pytest.mark.skipif(not shutil.which("curl"), reason="INCOMPLETE: curl not installed")
def test_curl_smtp_client(csrv):
    admin = csrv.admin()
    eml = Path(tempfile.mkdtemp()) / "m.eml"
    eml.write_bytes("From: c@curl.test\r\nTo: r@curl.test\r\nSubject: curl zażółć\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nhello from curl\r\n".encode())
    r = subprocess.run(["curl", "-sS", "--url", f"smtp://127.0.0.1:{csrv.smtp_port}", "--mail-from", "c@curl.test", "--mail-rcpt", "r@curl.test",
                        "-T", str(eml)], capture_output=True, text=True, timeout=60)
    assert r.returncode == 0, r.stderr
    page = admin.wait_messages(1, searchTerms="curl")
    m = page["results"][0]
    assert m["subject"] == "curl zażółć"
    assert "hello from curl" in admin.get(f"/api/Messages/{m['id']}/plaintext").text


@pytest.mark.layer("compat")
@pytest.mark.covers("TEST.compat", "SMTP.receive")
def test_smtplib_variants_helo_ehlo_8bit_and_bytes(csrv):
    admin = csrv.admin()
    with smtplib.SMTP("127.0.0.1", csrv.smtp_port) as c:
        c.helo("legacy.client")
        c.sendmail("a@legacy.test", ["b@legacy.test"], b"Subject: legacy helo\r\n\r\nplain ascii\r\n")
    with smtplib.SMTP("127.0.0.1", csrv.smtp_port) as c:
        c.ehlo()
        c.sendmail("a@8bit.test", ["b@8bit.test"], "Subject: 8bit\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nzażółć gęślą jaźń\r\n".encode(),
                   mail_options=["BODY=8BITMIME"])
    page = admin.wait_messages(2)
    subj = {m["subject"]: m for m in page["results"]}
    assert {"legacy helo", "8bit"} <= set(subj)
    assert "zażółć gęślą jaźń" in admin.get(f"/api/Messages/{subj['8bit']['id']}/plaintext").text


