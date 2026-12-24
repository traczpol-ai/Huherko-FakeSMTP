"""ADR-098: the keys of the session cookies are encrypted with a certificate outside the data directory (Linux, macOS)."""
import os
import subprocess
import sys
from pathlib import Path

import pytest

from harness import Server, find_app

pytestmark = [pytest.mark.layer("regression"), pytest.mark.covers("AUTH.session_keys"),
              pytest.mark.skipif(sys.platform == "win32", reason="On Windows the system encrypts the keys")]

APP_DIR = Path(find_app()[-1]).parent


@pytest.fixture()
def server(tmp_path):
    s = Server(env={"SessionKeys__CertificateDirectory": str(tmp_path / "certificate")})
    s.start()
    yield s
    s.cleanup()


def keys(server):
    return {f.name: f.read_text() for f in (server.dir / "data" / "session-keys").glob("key-*.xml")}


def test_session_survives_a_restart_but_not_the_loss_of_the_certificate(server, tmp_path):
    certificate = tmp_path / "certificate" / "session-keys.pfx"
    api = server.admin()
    assert certificate.stat().st_mode & 0o777 == 0o600
    assert len(keys(server)) == 1 and all("EncryptedData" in k and "masterKey" not in k for k in keys(server).values())
    assert "No XML encryptor" not in server.tail(200_000)

    server.restart()
    assert api.get("/api/Messages").status_code == 200

    server.stop()
    certificate.unlink()
    server.start()
    assert api.get("/api/Messages").status_code == 401
    assert server.admin().get("/api/Messages").status_code == 200


def test_a_command_line_tool_of_another_account_leaves_the_keys_alone(server, tmp_path):
    server.admin()
    before = keys(server)
    r = subprocess.run(find_app() + ["--deployment-info", f"--baseappdatapath={server.dir / 'data'}"], capture_output=True, text=True, timeout=60, cwd=APP_DIR,
                       env={**os.environ, "SessionKeys__CertificateDirectory": str(tmp_path / "other")})
    assert r.returncode == 0, r.stderr[-1500:]
    assert keys(server) == before and not (tmp_path / "other").exists()


def test_an_own_certificate_that_cannot_be_read_stops_the_start(server, tmp_path):
    r = subprocess.run(find_app() + ["--smtpport=0", "--imapport=", "--pop3port=", "--urls=http://127.0.0.1:0", f"--baseappdatapath={tmp_path / 'data'}"],
                       capture_output=True, text=True, timeout=60, cwd=APP_DIR,
                       env={**os.environ, "SessionKeys__CertificatePath": str(tmp_path / "missing.pfx"), "SessionKeys__CertificatePassword": "pfx-secret"})
    log = r.stdout + r.stderr
    assert r.returncode == 1 and "missing.pfx" in log and "SessionKeys:CertificatePath" in log, log[-1500:]
    assert "pfx-secret" not in log and "   at " not in log
