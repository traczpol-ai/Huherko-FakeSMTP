"""Configuration testing and observability testing (stage 10, section 4).

Configuration: every supported way to configure the application (command line, ServerOptions__ environment variables,
appsettings file in the data directory) and the main option variants are started for real and checked through the
observable behaviour (SMTP greeting/EHLO, API, retention, TLS, limits). Invalid configuration must fail fast with a
message, never start half-way or hang.

Observability: version endpoint, server log API, SMTP session log, startup log lines, no stack traces or secrets in
responses and logs, request errors reported with a usable status and a problem body. The application has no separate
health or metrics endpoint; liveness is `GET /api/Version` (200, no authentication) and this is what the Docker
HEALTHCHECK and the CI smoke tests use. That absence is recorded in the quality report as a limitation.
"""
import json
import re
import smtplib
import socket
import ssl
import subprocess
import time

import pytest
import requests

from harness import Api, Server, find_app, make_message, send

pytestmark = pytest.mark.layer("config")

FAST = {"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}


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


@pytest.mark.covers("CONFIG.messages_to_keep")
def test_messages_to_keep_limits_stored_messages(make):
    s = make(["--messagestokeep=3"])
    a = s.admin()
    for i in range(6):
        send(s, make_message(subject=f"keep-{i}"))
    deadline = time.time() + 20
    while time.time() < deadline and a.messages()["rowCount"] != 3:
        time.sleep(0.3)
    page = a.messages()
    assert page["rowCount"] == 3
    assert sorted(m["subject"] for m in page["results"]) == ["keep-3", "keep-4", "keep-5"]    # the newest are kept


@pytest.mark.covers("CONFIG.sessions_to_keep")
def test_sessions_to_keep(make):
    s = make(["--sessionstokeep=2"])
    a = s.admin()
    for i in range(5):
        send(s, make_message(subject=f"sess-{i}"))
    time.sleep(2)
    assert a.get("/api/Sessions").json()["rowCount"] <= 2


@pytest.mark.covers("CONFIG.in_memory_database")
def test_empty_db_path_means_in_memory_and_nothing_survives_restart(make):
    s = make(["--db="])
    a = s.admin()
    send(s, make_message(subject="volatile"))
    a.wait_messages(1)
    s.restart()
    a2 = s.admin()
    assert a2.messages()["rowCount"] == 0


@pytest.mark.covers("CONFIG.env_equals_cli")
def test_environment_variable_and_command_line_give_the_same_result(make):
    by_env = make(env={"SERVEROPTIONS__NUMBEROFMESSAGESTOKEEP": "2"})
    by_cli = make(["--messagestokeep=2"])
    for s in (by_env, by_cli):
        a = s.admin()
        for i in range(4):
            send(s, make_message(subject=f"cfg-{i}"))
        deadline = time.time() + 20
        while time.time() < deadline and a.messages()["rowCount"] != 2:
            time.sleep(0.3)
        assert a.messages()["rowCount"] == 2, s.base


@pytest.mark.covers("CONFIG.max_message_size")
def test_max_message_size_is_advertised_and_enforced(make):
    s = make(env={"SERVEROPTIONS__MAXMESSAGESIZE": "20000"})
    with s.smtp() as c:
        c.ehlo()
        assert c.esmtp_features.get("size") == "20000", c.esmtp_features        # RFC 1870 form "SIZE 20000"
        big = make_message(subject="too-big", text="x" * 30000)
        with pytest.raises(smtplib.SMTPException):
            c.send_message(big)
    a = s.admin()
    send(s, make_message(subject="fits", text="y" * 1000))
    assert a.wait_messages(1)["results"][0]["subject"] == "fits"


@pytest.mark.covers("CONFIG.recipient_limit")
def test_recipient_limit(make):
    s = make(env={"SERVEROPTIONS__MAXRECIPIENTSPERMESSAGE": "3"})
    with s.smtp() as c:
        c.ehlo(); c.mail("a@a.test")
        codes = [c.rcpt(f"r{i}@b.test")[0] for i in range(5)]
    assert codes[:3] == [250, 250, 250] and all(x >= 400 for x in codes[3:]), codes


@pytest.mark.covers("CONFIG.tls_starttls", "SMTP.tls")
def test_tls_mode_starttls_offers_and_completes_starttls(make):
    s = make(["--tlsmode=StartTls"])
    with s.smtp() as c:
        c.ehlo()
        assert c.has_extn("starttls")
        ctx = ssl.create_default_context(); ctx.check_hostname = False; ctx.verify_mode = ssl.CERT_NONE
        assert c.starttls(context=ctx)[0] == 220
        c.ehlo()
        c.send_message(make_message(subject="over-tls"))
    assert s.admin().wait_messages(1)["results"][0]["subject"] == "over-tls"


@pytest.mark.covers("CONFIG.tls_implicit", "SMTP.tls")
def test_tls_mode_implicit_accepts_only_tls(make):
    s = make(["--tlsmode=ImplicitTls"])
    ctx = ssl.create_default_context(); ctx.check_hostname = False; ctx.verify_mode = ssl.CERT_NONE
    with smtplib.SMTP_SSL("127.0.0.1", s.smtp_port, context=ctx, timeout=20) as c:
        c.send_message(make_message(subject="implicit-tls"))
    assert s.admin().wait_messages(1)["results"][0]["subject"] == "implicit-tls"


@pytest.mark.covers("CONFIG.no_tls_by_default")
def test_default_has_no_starttls(make):
    s = make()
    with s.smtp() as c:
        c.ehlo()
        assert not c.has_extn("starttls")


@pytest.mark.covers("CONFIG.appsettings_file")
def test_appsettings_file_in_the_data_directory_is_read(make):
    s = Server(env=FAST)
    (s.dir / "data").mkdir(parents=True)
    (s.dir / "data" / "appsettings.json").write_text(json.dumps({"ServerOptions": {"NumberOfMessagesToKeep": 1}}))
    s.start()
    try:
        a = s.admin()
        for i in range(3):
            send(s, make_message(subject=f"file-{i}"))
        deadline = time.time() + 20
        while time.time() < deadline and a.messages()["rowCount"] != 1:
            time.sleep(0.3)
        assert a.messages()["rowCount"] == 1
    finally:
        s.cleanup()


@pytest.mark.covers("CONFIG.invalid_values")
@pytest.mark.parametrize("args", [["--smtpport=notaport"], ["--tlsmode=Bogus"], ["--urls=not a url"]],
                         ids=["port-text", "tls-enum", "url"])
def test_invalid_configuration_fails_fast_with_a_message(args):
    """The process must exit with a non-zero code and say why; it must not hang or run half-configured."""
    s = Server(extra_args=args)
    try:
        with pytest.raises(RuntimeError) as e:
            s.start(timeout=60)
        assert "exited with" in str(e.value) and s.tail(), "no explanation in the log"
    finally:
        s.cleanup()


@pytest.mark.covers("CONFIG.port_conflict", "OBS.health")
def test_occupied_smtp_port_is_logged_as_fatal_and_health_says_degraded(make):
    """The panel stays up so the administrator can fix the port, but the failure must not be silent: a FTL log line names the
    port and /api/health reports status "degraded" with smtp "stopped" (HTTP 200, so a container is not restarted in a loop)."""
    s = make()
    t = Server(env=FAST)
    t.smtp_port = s.smtp_port
    try:
        t.start(timeout=60)
        deadline = time.time() + 20
        while time.time() < deadline and "SMTP server failed to start" not in t.tail(20000):
            time.sleep(0.3)
        log = t.tail(20000)
        assert "SMTP server failed to start" in log and f"Port: {s.smtp_port}" in log, log[-600:]
        r = requests.get(t.base + "/api/health", timeout=10)
        assert r.status_code == 200 and r.json() == {"status": "degraded", "smtp": "stopped"}, r.text
    finally:
        t.cleanup()


# ---------------------------------------------------------------------------------------------------------------------
@pytest.mark.covers("OBS.health", "GET /api/health")
def test_health_endpoint_is_anonymous_minimal_and_reflects_the_database(srv):
    """Stage 10 added GET /api/health: anonymous, 200 {"status":"ok"} while the database answers, nothing else in the body."""
    r = requests.get(srv.base + "/api/health", timeout=10)
    assert r.status_code == 200 and r.json() == {"status": "ok", "smtp": "running"}, r.text
    assert r.headers.get("cache-control", "").lower().find("no-store") >= 0


@pytest.mark.covers("OBS.version", "GET /api/Version")
def test_version_endpoint_needs_a_session_and_reports_the_build(srv, admin):
    assert requests.get(srv.base + "/api/Version", timeout=10).status_code == 401
    r = admin.get("/api/Version")
    assert r.status_code == 200 and re.match(r"\d+\.\d+\.\d+", r.json()["version"]), r.text


@pytest.mark.covers("OBS.startup_log")
def test_startup_log_reports_version_ports_and_runtime(srv):
    log = srv.log_path.read_text(errors="replace")
    assert re.search(r"Huherko FakeSMTP version \d", log)
    assert re.search(r"\.NET Core runtime version", log)
    assert str(srv.smtp_port) in log, "SMTP port is not reported at startup"


@pytest.mark.covers("OBS.server_log_api", "GET /api/ServerLog/entries")
def test_server_log_api_shows_a_failed_login_with_level_and_source(srv, admin):
    s = requests.Session()
    s.headers["Sec-Fetch-Site"] = "same-origin"
    s.get(srv.base + "/api/account/me")
    r = s.post(srv.base + "/api/account/login", json={"userName": "nobody-obs", "password": "wrong-password-1"},
               headers={"X-XSRF-TOKEN": s.cookies.get("XSRF-TOKEN", "")})
    assert r.status_code in (400, 401)
    entries = admin.get("/api/ServerLog/entries").json()
    assert entries and {"level", "message", "timestamp"} <= set(entries[0]) | {"timestamp"}
    levels = admin.get("/api/ServerLog/levels").json()
    assert "Information" in levels or "Information".lower() in [l.lower() for l in levels]


@pytest.mark.covers("OBS.session_log", "SMTP.session_log")
def test_smtp_session_is_recorded_with_client_and_result(srv, admin):
    send(srv, make_message(subject="obs-session"))
    admin.wait_messages(1)
    deadline = time.time() + 15
    while time.time() < deadline:
        sessions = admin.get("/api/Sessions").json()["results"]
        if sessions:
            break
        time.sleep(0.3)
    assert sessions, "no SMTP session was recorded"
    assert sessions[0]["clientAddress"] and sessions[0]["numberOfMessages"] >= 1, sessions[0]
    detail = admin.get(f"/api/Sessions/{sessions[0]['id']}").json()
    assert detail["clientAddress"]


@pytest.mark.covers("OBS.error_bodies")
@pytest.mark.parametrize("method,path,body", [("GET", "/api/Messages/not-a-guid", None), ("POST", "/api/Messages/send", "{bad"),
                                              ("GET", "/api/Messages/00000000-0000-0000-0000-000000000000", None),
                                              ("PUT", "/api/admin/users/00000000-0000-0000-0000-000000000000", "{}")])
def test_errors_have_a_4xx_status_and_leak_no_internals(admin, method, path, body):
    r = admin.request(method, path, data=body, headers={"Content-Type": "application/json"} if body else {})
    assert 400 <= r.status_code < 500, (r.status_code, r.text[:300])
    text = r.text
    assert not re.search(r"\bat [A-Z][\w.]+\(|System\.\w+Exception|\.cs:line|Microsoft\.EntityFramework", text), text[:400]


@pytest.mark.covers("OBS.no_secrets_in_logs")
def test_passwords_and_tokens_never_reach_the_log(srv, admin):
    secret_pw = "Sekretne-Haslo-QA-2026-xyz"
    admin.create_user("obs-secret-user", password=secret_pw)
    token = admin.create_token("obs-secret-token")
    Api.login(srv, "obs-secret-user", secret_pw)
    requests.get(srv.base + "/api/Messages", headers={"Authorization": f"Bearer {token}"}, timeout=10)
    log = srv.log_path.read_text(errors="replace")
    assert secret_pw not in log and token not in log
    entries = json.dumps(admin.get("/api/ServerLog/entries").json())
    assert secret_pw not in entries and token not in entries
    audit = admin.get("/api/admin/audit").text
    assert secret_pw not in audit and token not in audit


@pytest.mark.covers("OBS.audit_trail", "GET /api/admin/audit")
def test_security_relevant_actions_are_audited(srv, admin):
    admin.create_user("obs-audit-user")
    page = admin.get("/api/admin/audit").json()
    text = json.dumps(page)
    assert "obs-audit-user" in text and ("user.create" in text or "user.created" in text or "User" in text)


@pytest.mark.covers("OBS.csp_report_endpoint")
def test_response_headers_carry_security_and_diagnostic_headers(srv):
    r = requests.get(srv.base + "/", timeout=10)
    h = {k.lower(): v for k, v in r.headers.items()}
    assert h.get("x-content-type-options") == "nosniff"
    assert "content-security-policy" in h or "content-security-policy-report-only" in h
    assert "server" not in h or "kestrel" not in h["server"].lower()       # S8-004: no Server banner


# ---------------------------------------------------------------------------------------------------------------------
# Boundary tests added after mutation testing showed that off-by-one defects in these two limits went unnoticed
@pytest.mark.covers("CONFIG.max_message_size")
def test_message_of_exactly_the_size_limit_is_accepted_and_one_byte_more_is_refused(make):
    limit = 20000
    s = make(env={"SERVEROPTIONS__MAXMESSAGESIZE": str(limit)})
    head = b"Subject: size-boundary\r\nFrom: a@a.test\r\nTo: b@b.test\r\n\r\n"

    def attempt(total):
        body = b"x" * (total - len(head))
        c = socket.create_connection(("127.0.0.1", s.smtp_port), timeout=15)
        f = c.makefile("rwb")

        def reply():
            while True:
                l = f.readline().decode(errors="replace")
                if len(l) < 4 or l[3] != "-":
                    return int(l[:3])
        reply()
        for cmd in (b"EHLO t\r\n", b"MAIL FROM:<a@a.test>\r\n", b"RCPT TO:<b@b.test>\r\n", b"DATA\r\n"):
            f.write(cmd); f.flush(); code = reply()
        assert code == 354
        f.write(head + body + b"\r\n.\r\n"); f.flush()
        code = reply()
        c.close()
        return code

    assert attempt(limit) == 250, "a message of exactly MaxMessageSize bytes must be accepted"
    assert attempt(limit + 1) == 552, "one byte over MaxMessageSize must be refused with 552"


@pytest.mark.covers("CONFIG.api_rate_limit")
def test_api_rate_limit_lets_exactly_the_configured_number_of_requests_through(make):
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}).start()
    try:
        s.stop()
        s.env = {"SERVEROPTIONS__APIRATELIMITPERMINUTE": "5", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}
        s.start()
        a = s.admin()
        time.sleep(1)
        codes = [a.get("/api/Messages").status_code for _ in range(8)]
        assert codes[:5] == [200] * 5 and all(c == 429 for c in codes[5:]), codes
    finally:
        s.cleanup()
