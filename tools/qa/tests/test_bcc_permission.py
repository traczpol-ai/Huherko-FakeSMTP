"""ADR-091: the Bcc header is shown only to a user with the permission "Can see all recipients", over every way to read a message."""
import imaplib
import io
import poplib
import time
import zipfile

import pytest

from harness import Api, Server

pytestmark = pytest.mark.layer("api")
PW = "Tymczasowe-Haslo-Zielone-2026"
EXPORTS = ["EXPORT_EML", "EXPORT_CSV", "EXPORT_XLSX", "EXPORT_MSG"]
HIDDEN = "hidden.reader@example.com"
RAW = ("From: sender@example.com\r\nTo: visible@example.com\r\nBcc: {0},\r\n second.hidden@example.com\r\nResent-Bcc: {0}\r\n"
       "Subject: Quarterly figures\r\nMessage-ID: <bcc-1@example.com>\r\n\r\nThe body stays the same.\r\n").format(HIDDEN)


@pytest.fixture(scope="module")
def world():
    s = Server(env={"ServerOptions__ImapSecureConnectionRequired": "false", "ServerOptions__Pop3SecureConnectionRequired": "false"}).start()
    admin = s.admin()
    with s.smtp() as c:
        c.sendmail("sender@example.com", ["visible@example.com", HIDDEN], RAW.encode())
    message = admin.wait_messages(1)["results"][0]["id"]
    users = {}
    for name, flag in (("bccno", False), ("bccyes", True)):
        uid = admin.create_user(name, PW, canViewAllRecipients=flag)["id"]
        r = admin.put(f"/api/admin/users/{uid}/access-rules", json={"rules": [{"type": "RECIPIENT_EMAIL", "value": "visible@example.com"}]})
        assert r.status_code == 200, r.text
        assert admin.put(f"/api/admin/users/{uid}", json={"mustChangePassword": False}).status_code == 200
        api = Api.login(s, name, PW)
        r = admin.put(f"/api/admin/export-permissions/users/{uid}", json={"permissions": EXPORTS})
        assert r.status_code in (200, 204), r.text
        users[name] = (uid, api)
    yield s, admin, message, users
    s.cleanup()


def over_imap(s, user, password):
    c = imaplib.IMAP4("127.0.0.1", s.imap_port)
    c.login(user, password)
    c.select("INBOX")
    whole = c.fetch("1", "(BODY.PEEK[])")[1][0][1]
    header = c.fetch("1", "(BODY.PEEK[HEADER.FIELDS (BCC RESENT-BCC TO)])")[1][0][1]
    found = c.search(None, "TO", '"hidden.reader"')[1][0].split()
    c.logout()
    return whole + header, found


def over_pop3(s, user, password):
    p = poplib.POP3("127.0.0.1", s.pop3_port, timeout=10)
    p.user(user); p.pass_(password)
    size = p.list(1).split()[-1]
    lines, top = p.retr(1)[1], p.top(1, 0)[1]
    p.quit()
    data = b"\r\n".join(lines) + b"\r\n"
    assert len(data) - int(size) in (0, 2), "the announced size is the size of what is sent (the last line end is added on sending)"
    return data + b"\r\n".join(top)


def exported(api, message, fmt):
    r = api.post("/api/exports", json={"format": fmt, "mode": "selected", "messageIds": [message]})
    assert r.status_code == 202, r.text
    end = time.time() + 60
    while time.time() < end:
        job = api.get(f"/api/exports/{r.json()['id']}").json()
        if str(job["status"]).lower() in ("completed", "failed"):
            break
        time.sleep(0.2)
    data = api.get(f"/api/exports/{r.json()['id']}/download").content
    if data[:2] == b"PK":
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            data = b"".join(z.read(n) for n in z.namelist())
    return data


def read_everywhere(s, api, user, password, message):
    parts = [""]
    todo = list(api.get(f"/api/Messages/{message}").json()["parts"])
    while todo:
        part = todo.pop()
        todo += part.get("childParts") or []
        parts += [f"/part/{part['id']}/source", f"/part/{part['id']}/raw"]
    assert len(parts) > 1
    pages = {p: api.get(f"/api/Messages/{message}{p}") for p in (*parts, "/source", "/raw", "/download")}
    assert {r.status_code for r in pages.values()} == {200}, {k: v.status_code for k, v in pages.items()}
    out = {"api" + k: r.content for k, r in pages.items()}
    out["imap"], out["imap search"] = over_imap(s, user, password)
    out["pop3"] = over_pop3(s, user, password)
    for fmt in ("eml", "csv", "xlsx", "msg"):
        out["export " + fmt] = exported(api, message, fmt)
    return out


@pytest.mark.covers("ACL.bcc_header", "SMTP.envelope_bcc")
def test_without_the_permission_no_way_of_reading_shows_the_bcc(world):
    s, admin, message, users = world
    seen = read_everywhere(s, users["bccno"][1], "bccno", PW, message)
    assert seen.pop("imap search") == [], "a search must not confirm a hidden address"
    for way, data in seen.items():
        flat = data.replace(b"\x00", b"")   # MSG stores text as UTF-16
        assert b"hidden.reader" not in flat and b"second.hidden" not in flat, way
    for way in ("api/raw", "api/download", "imap", "pop3", "export eml"):
        assert b"Quarterly figures" in seen[way] and b"The body stays the same." in seen[way], way
        assert b"bcc" not in seen[way].lower().replace(b"bcc-1@example.com", b""), way


@pytest.mark.covers("ACL.bcc_header", "SMTP.envelope_bcc")
def test_with_the_permission_every_way_of_reading_shows_the_bcc(world):
    s, admin, message, users = world
    seen = read_everywhere(s, users["bccyes"][1], "bccyes", PW, message)
    assert len(seen.pop("imap search")) == 1
    for way in ("api/raw", "api/download", "imap", "pop3", "export eml"):
        assert b"hidden.reader" in seen[way] and b"second.hidden" in seen[way], way
    assert seen["api/download"].replace(b"\r\n", b"\n").rstrip().endswith(RAW.encode().replace(b"\r\n", b"\n").rstrip()), "the stored message is unchanged"


@pytest.mark.covers("ACL.bcc_header", "PUT /api/admin/users/{id}")
def test_the_administrator_gives_and_takes_the_permission_at_once(world):
    s, admin, message, users = world
    uid, api = users["bccno"]
    source = lambda: api.get(f"/api/Messages/{message}/raw").content
    assert b"hidden.reader" not in source()
    try:
        assert admin.put(f"/api/admin/users/{uid}", json={"canViewAllRecipients": True}).status_code == 200
        api = Api.login(s, "bccno", PW)
        assert b"hidden.reader" in source()
        assert b"hidden.reader" in over_pop3(s, "bccno", PW)
    finally:
        assert admin.put(f"/api/admin/users/{uid}", json={"canViewAllRecipients": False}).status_code == 200
    api = Api.login(s, "bccno", PW)
    assert b"hidden.reader" not in source()
    assert b"hidden.reader" not in over_pop3(s, "bccno", PW)
    assert api.put(f"/api/admin/users/{uid}", json={"canViewAllRecipients": True}).status_code in (401, 403), "a user cannot give it to itself"
