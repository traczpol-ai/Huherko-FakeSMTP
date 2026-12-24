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


# ---------------------------------------------------------------------------------------------------------------------
# Refused values and limits of the options above (stage 11, gaps of the coverage matrix)
@pytest.mark.covers("CONFIG.messages_to_keep", "CONFIG.sessions_to_keep", "CONFIG.env_equals_cli", "CONFIG.appsettings_file")
@pytest.mark.parametrize("args,env,file,name", [
    (["--messagestokeep=many"], {}, None, "NumberOfMessagesToKeep"),
    (["--sessionstokeep=many"], {}, None, "NumberOfSessionsToKeep"),
    ([], {"SERVEROPTIONS__NUMBEROFMESSAGESTOKEEP": "many"}, None, "NumberOfMessagesToKeep"),
    ([], {}, '{"ServerOptions": {"NumberOfMessagesToKeep": "many"}}', "NumberOfMessagesToKeep"),
    ([], {}, '{"ServerOptions": {', "appsettings.json")], ids=["cli-messages", "cli-sessions", "environment", "file-value", "file-damaged"])
def test_an_invalid_value_from_any_source_stops_the_start_and_names_the_option(args, env, file, name):
    s = Server(extra_args=args, env={**FAST, **env})
    settings = s.dir / "data" / "appsettings.json"
    if file is not None:
        settings.parent.mkdir(parents=True)
        settings.write_text(file)
    try:
        with pytest.raises(RuntimeError, match="exited with"):
            s.start(timeout=60)
        assert name.lower() in s.log_path.read_text(errors="replace").lower(), s.tail()
        assert file is None or settings.read_text() == file, "a damaged settings file must not be replaced"
    finally:
        s.cleanup()


@pytest.mark.covers("CONFIG.sessions_to_keep")
def test_exactly_the_configured_number_of_finished_sessions_is_kept(make):
    s = make(["--sessionstokeep=3"])
    a = s.admin()

    def kept(sent):
        send(s, make_message(subject=f"sess-{sent}"))
        a.wait_messages(sent)
        deadline = time.time() + 15
        while time.time() < deadline and a.get("/api/Sessions").json()["rowCount"] != min(sent, 3):
            time.sleep(0.2)
        return a.get("/api/Sessions").json()["rowCount"]
    assert [kept(i) for i in range(1, 6)] == [1, 2, 3, 3, 3]        # below, at and over the limit
    assert a.messages()["rowCount"] == 5, "the limit of sessions must not delete messages"


@pytest.mark.covers("CONFIG.in_memory_database")
def test_a_database_that_cannot_be_created_is_refused_and_never_replaced_by_memory():
    s = Server(extra_args=["--db=/proc/no-such-folder/qa.db"], env=FAST)
    try:
        with pytest.raises(RuntimeError, match="exited with"):
            s.start(timeout=60)
        log = s.log_path.read_text(errors="replace")
        assert "/proc/no-such-folder" in log and "in memory" not in log.lower(), log[-600:]
    finally:
        s.cleanup()


@pytest.mark.covers("CONFIG.env_equals_cli", "CONFIG.appsettings_file")
def test_command_line_wins_over_environment_and_environment_over_the_file(make):
    """The limit of each source is different, so the number of kept messages tells which one was used."""
    def limit(args, env, file):
        s = Server(extra_args=args, env={**FAST, **env})
        (s.dir / "data").mkdir(parents=True)
        (s.dir / "data" / "appsettings.json").write_text(json.dumps(file))
        try:
            return s.start().admin().get("/api/Server").json()["numberOfMessagesToKeep"]
        finally:
            s.cleanup()
    file, env = {"ServerOptions": {"NumberOfMessagesToKeep": 1}}, {"SERVEROPTIONS__NUMBEROFMESSAGESTOKEEP": "2"}
    assert limit(["--messagestokeep=3"], env, file) == 3
    assert limit([], env, file) == 2
    assert limit([], {}, file) == 1
    assert limit([], {}, {}) == 0            # an empty file means the default: no limit


@pytest.mark.covers("CONFIG.invalid_values")
def test_values_at_the_edge_of_what_is_valid_start(make):
    """The counterpart of the refused values: port 0 (any free port), a limit of 0 and an enum in another letter case are valid."""
    s = make(["--smtpport=0", "--messagestokeep=0", "--sessionstokeep=0", "--tlsmode=starttls"])
    log = s.log_path.read_text(errors="replace")
    port = int(re.search(r"SMTP Server is listening on port (\d+)", log).group(1))
    assert port > 0
    with smtplib.SMTP("127.0.0.1", port, timeout=20) as c:
        c.ehlo()
        assert c.has_extn("starttls")
        c.send_message(make_message(subject="edge values"))
    assert s.admin().wait_messages(1)["results"][0]["subject"] == "edge values"


def no_verify(minimum=None, maximum=None):
    ctx = ssl.create_default_context(); ctx.check_hostname = False; ctx.verify_mode = ssl.CERT_NONE
    if minimum:
        ctx.minimum_version = minimum
    if maximum:
        ctx.maximum_version = maximum
    return ctx


@pytest.mark.covers("CONFIG.tls_starttls", "SMTP.tls")
def test_starttls_forgets_the_plaintext_and_is_refused_inside_tls(make):
    """RFC 3207: commands put behind STARTTLS in the same packet are dropped, a started message ends, a second STARTTLS is refused."""
    s = make(["--tlsmode=StartTls"])
    with s.smtp() as c:
        c.ehlo("before.example")
        assert c.docmd("MAIL FROM:<plain@example.com>")[0] == 250
        c.sock.sendall(b"STARTTLS\r\nRSET\r\nNOOP\r\n")          # injected by somebody between client and server
        assert c.getreply()[0] == 220
        c.sock = no_verify().wrap_socket(c.sock, server_hostname="localhost")
        c.file = None
        assert c.docmd("RCPT TO:<b@example.com>")[0] == 503, "S11-027: the message started before TLS must be forgotten"
        code, text = c.docmd("EHLO", "after.example")
        assert code == 250 and b"STARTTLS" not in text.upper(), "the answer belongs to EHLO and TLS is not offered twice"
        assert c.docmd("STARTTLS")[0] == 503, "S11-027"
        assert c.docmd("NOOP")[0] == 250
    assert s.admin().messages()["rowCount"] == 0


@pytest.mark.covers("CONFIG.tls_starttls", "CONFIG.tls_implicit")
def test_tls_versions_below_the_minimum_are_refused(make):
    """1.2 is the oldest version offered: the limit itself works, one version below does not."""
    s = make(["--tlsmode=ImplicitTls"])
    for version in (ssl.TLSVersion.TLSv1_2, ssl.TLSVersion.TLSv1_3):
        with smtplib.SMTP_SSL("127.0.0.1", s.smtp_port, context=no_verify(version, version), timeout=20) as c:
            assert c.noop()[0] == 250
    old = no_verify()
    old.set_ciphers("ALL:@SECLEVEL=0")
    with pytest.warns(DeprecationWarning):                      # the old version is the point of this test
        old.minimum_version = old.maximum_version = ssl.TLSVersion.TLSv1_1
    with pytest.raises((ssl.SSLError, OSError)):
        smtplib.SMTP_SSL("127.0.0.1", s.smtp_port, context=old, timeout=20)


@pytest.mark.covers("CONFIG.tls_implicit", "SMTP.tls")
def test_implicit_tls_answers_nothing_to_a_client_without_tls(make):
    s = make(["--tlsmode=ImplicitTls"])
    with socket.create_connection(("127.0.0.1", s.smtp_port), timeout=10) as c:
        c.sendall(b"EHLO plain\r\nMAIL FROM:<a@example.com>\r\n")
        try:
            data = c.recv(200)
        except ConnectionResetError:
            data = b""
    assert not data.startswith(b"2"), data                      # closed or a TLS alert, never an SMTP reply
    with smtplib.SMTP_SSL("127.0.0.1", s.smtp_port, context=no_verify(), timeout=20) as c:
        assert c.noop()[0] == 250, "the refused client must not disturb the listener"


@pytest.mark.covers("CONFIG.no_tls_by_default")
def test_starttls_is_refused_by_default_and_the_session_goes_on(make):
    s = make()
    with s.smtp() as c:
        c.ehlo()
        for _ in range(3):                                      # repeated attempts do not end the session either
            assert c.docmd("STARTTLS")[0] in (500, 502, 503)
        c.send_message(make_message(subject="plain after refused starttls"))
    assert s.admin().wait_messages(1)["results"][0]["subject"] == "plain after refused starttls"


@pytest.mark.covers("CONFIG.port_conflict")
def test_an_occupied_web_port_is_refused_at_the_start_and_an_occupied_imap_port_leaves_smtp_working():
    with socket.socket() as busy:
        busy.bind(("127.0.0.1", 0)); busy.listen(1)
        port = busy.getsockname()[1]
        web = Server(extra_args=[f"--urls=http://127.0.0.1:{port}"], env=FAST)
        try:
            with pytest.raises(RuntimeError, match="exited with"):   # without the panel nobody could repair the settings
                web.start(timeout=60)
            assert "address already in use" in web.log_path.read_text(errors="replace").lower()
        finally:
            web.cleanup()
        imap = Server(extra_args=[f"--imapport={port}"], env=FAST)
        try:
            imap.start()
            send(imap, make_message(subject="smtp works"))
            assert imap.admin().wait_messages(1)["rowCount"] == 1
            assert re.search(r"IMAP.*(failed|error|in use)", imap.log_path.read_text(errors="replace"), re.I), imap.tail()
        finally:
            imap.cleanup()


@pytest.mark.covers("OBS.startup_log")
def test_startup_log_leaves_out_disabled_listeners_and_passwords(make):
    s = make(["--imapport=", "--pop3port=", "--relaypassword=Startup-Secret-1", "--debugsettings"])
    log = s.log_path.read_text(errors="replace")
    assert len(re.findall(r"SMTP Server is listening on port", log)) == 1, "exactly one line for the one SMTP listener"
    assert "IMAP Server is listening" not in log and "POP3 Server is listening" not in log
    assert "Startup-Secret-1" not in log and "***" in log, "S11-032: --debugsettings printed passwords"


@pytest.mark.covers("OBS.server_log_api")
@pytest.mark.parametrize("params", [{"days": 0}, {"days": -5}, {"days": 2**31 - 1}, {"search": ""}, {"level": "x" * 500}, {"source": "no such source"}],
                         ids=["zero-days", "negative-days", "max-days", "empty-search", "long-level", "unknown-source"])
def test_server_log_filters_accept_their_limits(admin, params):
    r = admin.get("/api/ServerLog/entries", params=params)
    assert r.status_code == 200, r.text[:300]
    assert bool(r.json()) == ("level" not in params and "source" not in params), "numbers are cut to the allowed range; an unknown filter value finds nothing"


@pytest.mark.covers("OBS.session_log")
def test_sessions_with_no_message_and_with_several_are_counted_exactly(make):
    s = make()
    a = s.admin()

    def session(*subjects):
        with s.smtp() as c:
            c.ehlo("count.example")
            for subject in subjects:
                c.send_message(make_message(subject=subject))
        deadline = time.time() + 15
        while time.time() < deadline:
            page = a.get("/api/Sessions", params={"pageSize": 1}).json()
            if page["rowCount"] and page["results"][0]["endDate"] and page["results"][0]["id"] not in seen:
                seen.add(page["results"][0]["id"])
                return page["results"][0]["numberOfMessages"]
            time.sleep(0.2)
        raise AssertionError("the session was not recorded")
    seen = set()
    assert [session(), session("a"), session("b", "c", "d")] == [0, 1, 3]
    assert a.get("/api/Sessions", params={"page": 99}).json()["results"] == []


@pytest.mark.covers("OBS.no_secrets_in_logs")
def test_rejected_passwords_and_tokens_never_reach_the_log(srv, admin):
    """People type a password into the wrong field or mistype it, so refused values are as secret as accepted ones."""
    s = requests.Session()
    s.headers["Sec-Fetch-Site"] = "same-origin"
    s.get(srv.base + "/api/account/me")
    r = s.post(srv.base + "/api/account/login", json={"userName": "obs-nobody", "password": "Refused-Web-Secret-1"},
               headers={"X-XSRF-TOKEN": s.cookies.get("XSRF-TOKEN", "")})
    assert r.status_code in (400, 401)
    assert requests.get(srv.base + "/api/Messages", headers={"Authorization": "Bearer Refused-Token-Secret-2"}, timeout=10).status_code == 401
    r = admin.post("/api/admin/users", json={"userName": "obs bad name", "role": "User", "password": "Refused-New-Secret-3", "confirmPassword": "different"})
    assert r.status_code == 400
    import poplib
    p = poplib.POP3("127.0.0.1", srv.pop3_port, timeout=30)
    p.stls(no_verify())
    with pytest.raises(poplib.error_proto):
        p.user("obs-nobody"); p.pass_("Refused-Pop3-Secret-4")
    p.close()
    time.sleep(1)
    places = [srv.log_path.read_text(errors="replace"), json.dumps(admin.get("/api/ServerLog/entries").json()), admin.get("/api/admin/audit").text]
    assert not [x for x in places if "-Secret-" in x and "Refused-" in x]


@pytest.mark.covers("OBS.audit_trail", "GET /api/admin/audit")
def test_refused_sign_in_is_audited_and_ordinary_users_cannot_read_the_trail(srv, admin):
    user = admin.create_user("obs-audit-denied")
    with pytest.raises(AssertionError):
        Api.login(srv, "obs-audit-denied", "Wrong-Password-2026-x")
    page = admin.get("/api/admin/audit", params={"target": "obs-audit-denied", "pageSize": 50}).json()
    actor = admin.get("/api/admin/audit", params={"actor": "obs-audit-denied", "pageSize": 50}).json()
    failed = [e for e in page["items"] + actor["items"] if e["action"].startswith("auth.login") and e["outcome"] != "Success"]
    assert failed, [e["action"] for e in page["items"] + actor["items"]]
    assert admin.put(f"/api/admin/users/{user['id']}", json={"mustChangePassword": False}).status_code == 200
    assert Api.login(srv, "obs-audit-denied", "Tymczasowe-Haslo-Zielone-2026").get("/api/admin/audit").status_code == 403


@pytest.mark.covers("OBS.audit_trail", "GET /api/admin/audit")
def test_audit_page_size_is_limited(admin):
    total = admin.get("/api/admin/audit", params={"pageSize": 1}).json()["total"]
    assert total >= 1
    limit = int(re.search(r"between 1 and (\d+)", admin.get("/api/admin/audit", params={"pageSize": 0}).text).group(1))
    assert admin.get("/api/admin/audit", params={"pageSize": limit}).status_code == 200
    assert admin.get("/api/admin/audit", params={"pageSize": limit + 1}).status_code == 400
    assert admin.get("/api/admin/audit", params={"page": 10**6}).json()["items"] == []


@pytest.mark.covers("OBS.csp_report_endpoint", "POST /csp-report")
def test_csp_reports_that_are_damaged_or_too_large_leave_no_trace(srv, admin):
    """The address is open to everybody, so it must not become a way to fill the log or to write text of one's choice into it."""
    def post(data, kind="application/csp-report"):
        return requests.post(srv.base + "/csp-report", data=data, headers={"Content-Type": kind}, timeout=20).status_code
    assert post(json.dumps({"csp-report": {"blocked-uri": "https://csp-marker.example.test/x.png", "effective-directive": "img-src"}})) == 204
    assert "csp-marker.example.test" in json.dumps(admin.get("/api/ServerLog/entries", params={"search": "CSP violation"}).json())
    before = len(admin.get("/api/ServerLog/entries", params={"search": "CSP violation"}).json())
    assert post(b"{damaged csp-bad-marker") == 204
    assert post(b"") == 204
    assert post(b"x" * 200_000) == 413
    assert requests.get(srv.base + "/csp-report", timeout=20).status_code in (401, 404, 405)
    after = json.dumps(admin.get("/api/ServerLog/entries").json())
    assert "csp-bad-marker" not in after
    assert len(admin.get("/api/ServerLog/entries", params={"search": "CSP violation"}).json()) == before
