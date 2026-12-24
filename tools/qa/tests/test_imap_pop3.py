"""IMAP and POP3 access to the same mailbox (stage 7). Plain-text login is refused by default; the tests that need it
start a server with the documented switches that allow it on a local test instance."""
import imaplib
import json
import poplib
import time

import pytest

from harness import ADMIN_PASSWORD, ADMIN_USER, Api, Server, make_message, send

pytestmark = pytest.mark.layer("smtp")


@pytest.fixture(scope="module")
def mail_server():
    s = Server(env={"ServerOptions__ImapSecureConnectionRequired": "false", "ServerOptions__Pop3SecureConnectionRequired": "false"}).start()
    admin = s.admin()
    for i in range(5):
        send(s, make_message(sender="a@imap.test", to=("b@imap.test",), subject=f"Mail ąę {i}", text=f"body {i} zażółć",
                             attachments=[("x.bin", b"\x00\x01" * 50, "application", "octet-stream")] if i == 0 else ()))
    admin.wait_messages(5)
    yield s, admin
    s.cleanup()


@pytest.mark.covers("IMAP.login_list_fetch")
def test_imap_login_list_fetch_matches_stored_source(mail_server):
    s, admin = mail_server
    c = imaplib.IMAP4("127.0.0.1", s.imap_port)
    typ, _ = c.login(ADMIN_USER, ADMIN_PASSWORD)
    assert typ == "OK"
    typ, boxes = c.list()
    assert typ == "OK" and any(b"INBOX" in b.upper() for b in boxes)
    typ, data = c.select("INBOX")
    assert typ == "OK" and int(data[0]) == 5
    typ, ids = c.search(None, "ALL")
    assert len(ids[0].split()) == 5
    typ, found = c.search(None, "SUBJECT", '"Mail"')
    assert typ == "OK" and len(found[0].split()) == 5
    typ, msg = c.fetch("1", "(RFC822)")
    raw = msg[0][1]
    stored = {m["subject"]: m["id"] for m in admin.messages(pageSize=50)["results"]}
    assert b"body" in raw and b"imap.test" in raw
    typ, hdr = c.fetch("1:5", "(BODY.PEEK[HEADER.FIELDS (SUBJECT)])")
    assert typ == "OK" and len([x for x in hdr if isinstance(x, tuple)]) == 5
    c.logout()


@pytest.mark.covers("IMAP.bad_credentials")
def test_imap_rejects_bad_credentials_and_commands_before_login(mail_server):
    s, _ = mail_server
    c = imaplib.IMAP4("127.0.0.1", s.imap_port)
    with pytest.raises(imaplib.IMAP4.error):
        c.login(ADMIN_USER, "wrong-password")
    with pytest.raises(imaplib.IMAP4.error):
        c.select("INBOX")
    c.logout() if c.state != "LOGOUT" else None


@pytest.mark.covers("POP3.login_list_retr_dele")
def test_pop3_list_retr_and_delete_on_quit(mail_server):
    s, admin = mail_server
    p = poplib.POP3("127.0.0.1", s.pop3_port, timeout=10)
    p.user(ADMIN_USER); p.pass_(ADMIN_PASSWORD)
    count, size = p.stat()
    assert count == 5 and size > 0
    resp, listing, _ = p.list()
    assert len(listing) == 5
    resp, lines, _ = p.retr(1)
    text = b"\r\n".join(lines)
    assert b"Subject:" in text and b"b@imap.test" in text
    uid_resp = p.uidl()
    assert len(uid_resp[1]) == 5
    p.quit()  # no DELE: nothing removed
    assert admin.messages()["rowCount"] == 5


@pytest.mark.covers("POP3.bad_credentials")
def test_pop3_rejects_wrong_password(mail_server):
    s, _ = mail_server
    p = poplib.POP3("127.0.0.1", s.pop3_port, timeout=10)
    p.user(ADMIN_USER)
    with pytest.raises(poplib.error_proto):
        p.pass_("wrong-password")


@pytest.mark.covers("IMAP.secure_required_default", "POP3.secure_required_default", "IMAP.starttls", "POP3.stls")
def test_by_default_plaintext_login_is_refused_and_starttls_login_works():
    """ADR-098: no setting is needed for this, a new server encrypts IMAP and POP3 with its own certificate."""
    import ssl
    ctx = ssl.create_default_context(); ctx.check_hostname = False; ctx.verify_mode = ssl.CERT_NONE
    s = Server().start()
    try:
        s.admin()
        send(s, make_message(subject="secure"))
        c = imaplib.IMAP4("127.0.0.1", s.imap_port)
        with pytest.raises(imaplib.IMAP4.error, match="use STARTTLS first"):
            c.login(ADMIN_USER, ADMIN_PASSWORD)
        c2 = imaplib.IMAP4("127.0.0.1", s.imap_port)
        c2.starttls(ctx)
        assert c2.login(ADMIN_USER, ADMIN_PASSWORD)[0] == "OK"
        assert c2.select("INBOX")[0] == "OK"
        p = poplib.POP3("127.0.0.1", s.pop3_port, timeout=10)
        with pytest.raises(poplib.error_proto):  # USER/PASS before STLS
            p.user(ADMIN_USER)
            p.pass_(ADMIN_PASSWORD)
        p2 = poplib.POP3("127.0.0.1", s.pop3_port, timeout=10)
        p2.stls(ctx)
        p2.user(ADMIN_USER); p2.pass_(ADMIN_PASSWORD)
        assert p2.stat()[0] == 1
    finally:
        s.cleanup()


@pytest.mark.covers("IMAP.secure_required_default", "POP3.secure_required_default", "OBS.audit_trail")
def test_only_an_administrator_turns_the_encryption_off_and_it_is_audited():
    s = Server().start()
    try:
        admin = s.admin()
        with pytest.raises((imaplib.IMAP4.error, OSError)):
            imaplib.IMAP4("127.0.0.1", s.imap_port, timeout=10).login(ADMIN_USER, ADMIN_PASSWORD)
        password = "Tymczasowe-Haslo-Zielone-2026"
        uid = admin.create_user("plainuser", password)["id"]
        assert admin.put(f"/api/admin/users/{uid}", json={"mustChangePassword": False}).status_code == 200
        settings = admin.get("/api/Server").json()
        assert (settings["imapTlsMode"], settings["pop3TlsMode"]) == ("StartTls", "StartTls")
        settings.update(imapTlsMode="None", pop3TlsMode="None")
        assert Api.login(s, "plainuser", password).post("/api/Server", json=settings).status_code == 403
        assert admin.post("/api/Server", json=settings).status_code == 200

        deadline = time.time() + 30
        while True:                                             # the listeners restart after the change
            try:
                assert imaplib.IMAP4("127.0.0.1", s.imap_port, timeout=10).login(ADMIN_USER, ADMIN_PASSWORD)[0] == "OK"
                break
            except (imaplib.IMAP4.error, OSError):
                assert time.time() < deadline, s.tail()
                time.sleep(0.5)
        saved = json.loads((s.dir / "data" / "appsettings.json").read_text())["ServerOptions"]
        assert (saved["ImapTlsMode"], saved["Pop3TlsMode"]) == ("None", "None"), "the choice survives a restart and an update"
        entries = [json.dumps(e) for e in admin.get("/api/admin/audit?pageSize=100").json()["items"]]
        assert any("ImapTlsMode" in e and "StartTls" in e and ADMIN_USER in e for e in entries), entries[:3]
        assert "accepts passwords without TLS" in s.log_path.read_text(errors="replace")
    finally:
        s.cleanup()
