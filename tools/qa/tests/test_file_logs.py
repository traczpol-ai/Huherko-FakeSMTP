"""Log files for Wazuh and other log collectors (ADR-093), checked on the running application.

A real process writes the files; the tests read them like a collector does: line by line, by the fixed file name, and across
a restart, kill -9 and a move to the archive. Every value that must stay out of the files is looked for in all of them.
"""
import json
import os
import re
import smtplib
import subprocess
import time
from pathlib import Path

import pytest
import requests

from harness import ADMIN_PASSWORD, Api, Server, find_app, make_message, send

pytestmark = pytest.mark.layer("config")

FAST = {"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}
LOGS = ("server", "audit", "read", "smtp-session", "csp")
USER_PASSWORD = "Tymczasowe-Haslo-Zielone-2026"


@pytest.fixture()
def make():
    started = []

    def _make(args=None, env=None):
        s = Server(extra_args=args or [], env={**FAST, **(env or {})}).start()
        started.append(s)
        return s
    yield _make
    for s in started:
        s.cleanup()


def folder(s) -> Path:
    return s.dir / "data" / "logs"


def lines(s, log, extension="json") -> list[str]:
    path = folder(s) / f"fakesmtp-{log}.{extension}"
    return path.read_text("utf-8").splitlines() if path.exists() else []


def events(s, log) -> list[dict]:
    return [json.loads(line) for line in lines(s, log)]


def wait(cond, what, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        value = cond()
        if value:
            return value
        time.sleep(0.1)
    raise AssertionError(what)


def wait_event(s, log, timeout=20, **fields) -> dict:
    return wait(lambda: next((e for e in events(s, log) if all(e.get(k) == v for k, v in fields.items())), None),
                f"no {fields} in the {log} file", timeout)


def enable(a, **settings):
    r = a.post("/api/Server", json={"fileLogEnabled": True, **settings})
    assert r.status_code == 200, r.text
    s = a.server
    wait(lambda: folder(s).is_dir() and any(folder(s).glob("fakesmtp-audit.*")), "no log files after the switch was turned on")


def everything(s) -> str:
    return "\n".join(p.read_text("utf-8") for p in folder(s).rglob("*") if p.is_file())


def login_attempt(s, user, password):
    r = requests.Session()
    r.headers["Sec-Fetch-Site"] = "same-origin"
    r.get(s.base + "/api/account/me")
    return r.post(s.base + "/api/account/login", json={"userName": user, "password": password},
                  headers={"X-XSRF-TOKEN": r.cookies.get("XSRF-TOKEN", "")})


@pytest.mark.covers("CONFIG.file_logs", "SEC.file_logs_no_secrets")
def test_off_by_default_and_all_five_logs_are_written_once_enabled(make):
    s = make()
    a = s.admin()
    settings = a.get("/api/Server").json()
    assert settings["fileLogEnabled"] is False and settings["fileLogFormat"] == "Json"
    assert Path(settings["fileLogDirectory"]) == folder(s)
    send(s, make_message(subject="before"))
    a.wait_messages(1)
    assert not folder(s).exists()

    enable(a)
    assert {p.name for p in folder(s).iterdir() if p.is_file()} == {f"fakesmtp-{log}.json" for log in LOGS}   # also the empty ones
    token = a.create_token("collector")
    assert login_attempt(s, "nobody", "Wrong-Password-Marker-1").status_code == 401
    a.create_user("jan", USER_PASSWORD)
    msg = make_message(subject="Zażółć \"gęślą\"", text="BODY-MARKER-77", attachments=[("a.bin", b"ATTACHMENT-MARKER", "application", "octet-stream")])
    send(s, msg)
    m = next(x for x in a.wait_messages(2)["results"] if x["subject"] != "before")
    a.get(f"/api/Messages/{m['id']}/source")
    r = requests.post(s.base + "/csp-report", headers={"Content-Type": "application/csp-report"}, data=json.dumps(
        {"csp-report": {"blocked-uri": "http://evil.test/x.js", "violated-directive": "script-src", "document-uri": s.base}}))
    assert r.status_code < 300, r.text

    failed = wait_event(s, "audit", event_action="auth.login.failed")
    assert failed["srcip"] == "127.0.0.1" and failed["outcome"] == "failure" and failed["severity"] == "warning"
    assert wait_event(s, "audit", event_action="user.created")["target_name"] == "jan"
    assert wait_event(s, "read", event_action="message.read.view")["target_name"] == "Zażółć \"gęślą\""
    session = wait_event(s, "smtp-session", event_action="smtp.session.completed")
    assert session["detail_message_count"] == 1 and session["srcip"] == "127.0.0.1"
    assert "evil.test" in wait_event(s, "csp", event_action="csp.violation")["message"]
    assert wait(lambda: [e for e in events(s, "server") if "SMTP message received" in e["message"]], "no server log")
    for log in LOGS:
        for e in events(s, log):
            assert e["log_type"] == log and e["product"] == "huherko-fakesmtp" and re.match(r"^\d{4}-\d\d-\d\dT[\d:.]+Z$", e["timestamp"]), e
            assert not any(isinstance(v, (dict, list)) for v in e.values()), e      # flat: Wazuh and Sentinel read it without a mapping

    text = everything(s)
    for secret in (token, "Wrong-Password-Marker-1", ADMIN_PASSWORD, USER_PASSWORD, "BODY-MARKER-77", "ATTACHMENT-MARKER"):
        assert secret not in text, secret


@pytest.mark.covers("CONFIG.file_logs_switch")
def test_switching_off_is_recorded_and_stops_writing_without_touching_the_smtp_server(make):
    s = make()
    a = s.admin()
    with s.smtp() as open_session:          # a session that stays open through both changes: the listeners must not restart
        open_session.ehlo()
        enable(a)
        assert a.post("/api/Server", json={"fileLogEnabled": False}).status_code == 200
        wait_event(s, "server", event_action="file_log.disabled")
        change = [e for e in events(s, "audit") if e["event_action"] == "settings.updated"]
        assert any("FileLogEnabled" in e["detail_changed_fields"] for e in change), change       # who switched it off is in the file
        assert open_session.noop()[0] == 250
    time.sleep(1)
    before = {log: lines(s, log) for log in LOGS}
    send(s, make_message(subject="after"))
    a.wait_messages(1)
    time.sleep(1.5)
    assert {log: lines(s, log) for log in LOGS} == before


@pytest.mark.covers("CONFIG.file_logs_formats")
@pytest.mark.parametrize("fmt,extension,check", [
    ("Ecs", "ecs.ndjson", lambda l: json.loads(l)["ecs"]["version"] and json.loads(l)["event"]["module"]),
    ("Gelf", "gelf.ndjson", lambda l: json.loads(l)["version"] == "1.1" and json.loads(l)["short_message"]),
    ("Cef", "cef.log", lambda l: re.search(r"CEF:0\|", l)),
    ("Leef", "leef.log", lambda l: re.search(r"LEEF:2\.0\|", l)),
])
def test_every_format_is_written_and_the_earlier_file_is_kept(make, fmt, extension, check):
    s = make()
    a = s.admin()
    enable(a)
    a.create_token("one")                   # an audit event in the first format
    wait(lambda: lines(s, "audit"), "no JSON events")
    assert a.post("/api/Server", json={"fileLogFormat": fmt}).status_code == 200
    wait(lambda: (folder(s) / f"fakesmtp-audit.{extension}").exists(), f"no {fmt} file")
    a.create_token("two")
    send(s, make_message(subject="x"))
    a.wait_messages(1)
    wait(lambda: lines(s, "smtp-session", extension), "no session")
    for log in ("audit", "server", "smtp-session"):
        for line in lines(s, log, extension):
            assert check(line), line
    # The events in the earlier format stay readable (they move to the archive on the next day) and nothing is added to them.
    old = [json.loads(line)["event_action"] for line in lines(s, "audit")]
    assert old and "smtp.session.completed" not in "".join(old) and len(lines(s, "smtp-session")) == 0


@pytest.mark.covers("CONFIG.file_logs_validation")
def test_settings_are_validated_and_only_for_the_administrator(make):
    s = make()
    a = s.admin()
    for bad in ({"fileLogFormat": "Xml"}, {"fileLogFormat": "1"}, {"fileLogRetentionDays": 0}, {"fileLogMaxFileSizeMb": 0},
                {"fileLogMaxFileSizeMb": 100, "fileLogMaxTotalSizeMb": 99}, {"fileLogDirectory": "/tmp/elsewhere"}):
        r = a.post("/api/Server", json={"fileLogEnabled": True, **bad})
        assert r.status_code == 400, (bad, r.status_code, r.text)
    assert a.get("/api/Server").json()["fileLogEnabled"] is False and not folder(s).exists()

    a.create_user("ola", USER_PASSWORD)
    u = Api.login(s, "ola", USER_PASSWORD)
    changed = u.post("/api/account/change-password", json={"currentPassword": USER_PASSWORD, "newPassword": "Inne-Haslo-Niebieskie-2026", "confirmPassword": "Inne-Haslo-Niebieskie-2026"})
    if changed.status_code < 300:
        u = Api.login(s, "ola", "Inne-Haslo-Niebieskie-2026")
    assert u.post("/api/Server", json={"fileLogEnabled": True}).status_code == 403
    seen = u.get("/api/Server")
    assert seen.status_code == 403 or not seen.json().get("fileLogDirectory")
    assert not folder(s).exists()


@pytest.mark.covers("CONFIG.file_logs_restart")
def test_files_continue_after_restart_and_kill_and_diagnostics_show_them(make):
    s = make()
    a = s.admin()
    enable(a)
    a.create_user("before-restart")
    wait_event(s, "audit", target_name="before-restart")
    for kill in (False, True):
        first = lines(s, "audit")
        s.restart(kill=kill)
        a = Api.login(s, "qaadmin", ADMIN_PASSWORD)
        a.create_user(f"after-{kill}".lower())
        wait_event(s, "audit", target_name=f"after-{kill}".lower())
        assert lines(s, "audit")[:len(first)] == first
        events(s, "server")                     # no broken line
    assert [e for e in events(s, "server") if "Now listening" in e["message"] or "SMTP server" in e["message"]]   # start of the process
    # A power failure can leave a truncated last line: the next event starts on a line of its own.
    s.stop()
    with open(folder(s) / "fakesmtp-audit.json", "a", encoding="utf-8") as f:
        f.write('{"message":"trunca')
    s.start()
    a = Api.login(s, "qaadmin", ADMIN_PASSWORD)
    a.create_user("after-crash")
    wait(lambda: any('"target_name":"after-crash"' in x and json.loads(x) for x in lines(s, "audit")), "no event after the cut line")
    assert '{"message":"trunca' in lines(s, "audit")

    status = a.get("/api/admin/diagnostics").json()["fileLog"]
    assert status["enabled"] and status["eventsDropped"] == 0 and status["error"] is None and status["eventsWritten"] > 0
    assert Path(status["directory"]) == folder(s)


@pytest.mark.covers("CONFIG.file_logs_cli")
def test_command_line_options_and_a_folder_that_cannot_be_written(make, tmp_path):
    target = tmp_path / "wazuh"
    s = make([f"--filelogdirectory={target}", "--filelog", "--filelogformat=Cef"])
    a = s.admin()
    wait(lambda: (target / "fakesmtp-audit.cef.log").exists() and (target / "fakesmtp-audit.cef.log").read_text(), "no file")
    if os.name == "posix":
        assert (target / "fakesmtp-audit.cef.log").stat().st_mode & 0o007 == 0      # not readable for everyone
    assert a.get("/api/Server").json()["lockedSettings"].get("fileLogFormat")

    # Values over the limits, which the panel refuses, are clamped instead of stopping the service.
    extreme = make([f"--filelogdirectory={tmp_path / 'extreme'}", "--filelog", "--filelogretentiondays=0", "--filelogmaxfilesize=99999"])
    shown = extreme.admin().get("/api/Server").json()
    assert (shown["fileLogRetentionDays"], shown["fileLogMaxFileSizeMb"]) == (1, 1024)

    blocked = tmp_path / "file"
    blocked.write_text("not a folder")
    b = make([f"--filelogdirectory={blocked}", "--filelog"])        # the application still starts and takes mail
    admin = b.admin()
    send(b, make_message(subject="works"))
    admin.wait_messages(1)
    report = wait(lambda: (lambda r: r if r["fileLog"]["error"] else None)(admin.get("/api/admin/diagnostics").json()), "no error in Diagnostics")
    assert any("Log files cannot be written" in w for w in report["warnings"])


@pytest.mark.covers("CONFIG.file_logs_rotation")
def test_a_full_file_moves_to_the_archive_and_no_line_is_lost(make):
    s = make(["--filelog", "--filelogmaxfilesize=1"])
    a = s.admin()
    sent = 0
    end = time.time() + 90
    with s.smtp() as c:
        while time.time() < end and not list((folder(s) / "archive").glob("fakesmtp-server-*.json")):
            for _ in range(100):
                c.sendmail("a@x.test", ["b@x.test"], f"Subject: r{sent}\r\n\r\nx\r\n")
                sent += 1
    archived = sorted((folder(s) / "archive").glob("fakesmtp-server-*.json"))
    assert archived, "the file did not reach 1 MB"
    s.stop()
    received = [e for p in [*archived, folder(s) / "fakesmtp-server.json"] for e in map(json.loads, p.read_text("utf-8").splitlines())
                if e["message"].startswith("SMTP message received")]
    assert len(received) == sent
    assert all(p.stat().st_size <= 1024 * 1024 for p in archived)


@pytest.mark.covers("SEC.file_logs_no_secrets")
def test_smtp_password_is_not_written(make):
    s = make(["--filelog"])
    a = s.admin()
    with s.smtp() as c:
        c.ehlo()
        try:
            c.login("ghost", "Smtp-Secret-Marker-5")
        except smtplib.SMTPException:
            pass
    a.get("/api/Sessions")
    wait(lambda: lines(s, "smtp-session"), "no session")
    text = everything(s)
    for secret in ("Smtp-Secret-Marker-5", "U210cC1TZWNyZXQtTWFya2VyLTU", "AGdob3N0AFNtdHAtU2VjcmV0LU1hcmtlci01"):
        assert secret not in text


@pytest.mark.covers("CONFIG.file_logs_cli_recovery")
def test_administrator_recovery_on_the_command_line_is_in_the_file(make):
    s = make()
    a = s.admin()
    enable(a)
    s.stop()

    def recover(password):
        return subprocess.run([*find_app(), "--reset-admin-password", "--admin-user", "rescue", f"--baseappdatapath={s.dir / 'data'}", "--db=qa.db"],
                              input=f"{password}\n{password}\n", capture_output=True, text=True, timeout=90,
                              cwd=str(Path(find_app()[-1]).parent), env={**os.environ, **FAST})
    refused = recover("short")
    assert refused.returncode != 0 and not [e for e in events(s, "audit") if e["event_action"] == "user.admin_recovered"]
    done = recover("Zielone-Haslo-Marker-2026")
    assert done.returncode == 0, done.stdout + done.stderr
    assert wait_event(s, "audit", event_action="user.admin_recovered", timeout=1)["target_name"] == "rescue"
    assert "Zielone-Haslo-Marker-2026" not in everything(s)
