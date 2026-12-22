"""Persistence across restart and recovery from failures (stage 7, sections 2.10 and 7F)."""
import glob
import os
import shutil
import socket
import sqlite3
import threading
import time

import pytest

from harness import Api, Server, make_message, send

pytestmark = pytest.mark.layer("recovery")


@pytest.fixture()
def own():
    s = Server().start()
    yield s
    s.cleanup()


def dbfile(s):
    found = glob.glob(str(s.dir / "**" / "qa.db"), recursive=True)
    assert found, "database file not found"
    return found[0]


@pytest.mark.covers("PERSIST.restart", "SMTP.receive", "GET /api/Messages/{id}/part/{partid}/content", "POST /api/admin/users", "POST /api/account/tokens")
def test_data_survives_graceful_restart(own):
    admin = own.admin()
    send(own, make_message(subject="persist ąę", attachments=[("p.bin", b"abc" * 100, "application", "octet-stream")]))
    row = admin.wait_messages(1)["results"][0]
    uid = admin.create_user("persisted")["id"]
    token = admin.create_token("keep")
    own.restart()
    admin2 = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
    page = admin2.messages()
    assert page["rowCount"] == 1 and page["results"][0]["id"] == row["id"] and page["results"][0]["subject"] == "persist ąę"
    a = admin2.get(f"/api/Messages/{row['id']}/attachments").json()[0]
    assert admin2.get(f"/api/Messages/{row['id']}/part/{a['partId']}/content", params={"download": "true"}).content == b"abc" * 100
    assert any(u["id"] == uid for u in admin2.get("/api/admin/users").json())
    assert Api.bearer(own, token).get("/api/Messages").status_code == 200  # token still valid
    send(own, make_message(subject="after restart"))
    assert admin2.wait_messages(2)["rowCount"] == 2


@pytest.mark.covers("RECOVERY.kill9", "SMTP.aborted_connections")
def test_kill9_during_delivery_keeps_committed_messages_and_restarts_clean(own):
    admin = own.admin()
    done = []

    def sender():
        for i in range(400):
            try:
                send(own, make_message(subject=f"k9 {i:04d}"))
                done.append(i)
            except Exception:
                return
    t = threading.Thread(target=sender); t.start()
    time.sleep(2.5)
    own.stop(kill=True)  # SIGKILL in the middle of traffic
    t.join(30)
    acknowledged = set(done)
    assert acknowledged, "no message was acknowledged before the kill"
    own.start()
    admin2 = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
    rows = admin2.messages(pageSize=1000)
    subjects = {r["subject"] for r in rows["results"]}
    lost = [i for i in acknowledged if f"k9 {i:04d}" not in subjects]
    assert not lost, f"{len(lost)} messages acknowledged with 250 OK are missing after kill -9: {lost[:10]}"
    assert len(subjects) == rows["rowCount"]  # no duplicates
    assert admin2.post("/api/admin/diagnostics/integrity-check").status_code == 200
    send(own, make_message(subject="healthy again"))
    assert admin2.wait_messages(rows["rowCount"] + 1)["rowCount"] == rows["rowCount"] + 1


@pytest.mark.covers("RECOVERY.smtp_interrupted_transfer")
def test_interrupted_large_transfer_stores_nothing_and_next_one_works(own):
    admin = own.admin()
    s = socket.create_connection(("127.0.0.1", own.smtp_port), timeout=10)
    f = s.makefile("rwb")
    f.readline()
    for cmd in (b"EHLO x\r\n", b"MAIL FROM:<a@a.test>\r\n", b"RCPT TO:<b@b.test>\r\n", b"DATA\r\n"):
        f.write(cmd); f.flush()
        line = f.readline()
        while line[3:4] == b"-":
            line = f.readline()
    try:
        f.write(b"Subject: cut\r\n\r\n" + b"x" * 3_000_000); f.flush()
    except (BrokenPipeError, ConnectionResetError):
        pass  # the server may already have dropped the oversized/aborted transfer: that is an acceptable outcome
    s.close()  # connection lost before the terminating dot
    time.sleep(1.5)
    assert admin.messages()["rowCount"] == 0
    send(own, make_message(subject="next one"))
    assert admin.wait_messages(1)["results"][0]["subject"] == "next one"


@pytest.mark.covers("RECOVERY.database_locked")
def test_database_locked_for_a_while_then_service_recovers(own):
    admin = own.admin()
    send(own, make_message(subject="before lock"))
    admin.wait_messages(1)
    con = sqlite3.connect(dbfile(own), timeout=1, isolation_level=None)
    pass
    con.execute("BEGIN IMMEDIATE")
    statuses = []
    try:
        for _ in range(3):
            try:
                statuses.append(admin.get("/api/Messages", timeout=40).status_code)
            except Exception as e:
                statuses.append(type(e).__name__)
        try:
            send(own, make_message(subject="during lock"))
        except Exception:
            pass
    finally:
        con.execute("ROLLBACK")
        con.close()
    time.sleep(2)
    assert admin.get("/api/Version").status_code == 200
    r = admin.messages()
    assert r["rowCount"] >= 1
    send(own, make_message(subject="after unlock"))
    assert any(m["subject"] == "after unlock" for m in admin.wait_messages(2)["results"])
    assert own.proc.poll() is None, "process died while the database was locked"


@pytest.mark.covers("RECOVERY.database_replaced")
def test_database_removed_and_restored_between_restarts(own):
    admin = own.admin()
    send(own, make_message(subject="precious"))
    admin.wait_messages(1)
    own.stop()
    db = dbfile(own)
    shutil.copy(db, db + ".bak")
    for ext in ("", "-wal", "-shm"):
        if os.path.exists(db + ext):
            os.rename(db + ext, db + ext + ".gone")
    own.start()  # new empty database: application must start and be usable (first administrator needed again)
    fresh = own.admin()
    assert fresh.messages()["rowCount"] == 0
    send(own, make_message(subject="into fresh db"))
    assert fresh.wait_messages(1)["results"][0]["subject"] == "into fresh db"
    own.stop()
    for ext in ("", "-wal", "-shm"):
        if os.path.exists(db + ext):
            os.remove(db + ext)
    shutil.copy(db + ".bak", db)
    own.start()
    restored = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
    assert [m["subject"] for m in restored.messages()["results"]] == ["precious"]


@pytest.mark.covers("RECOVERY.corrupt_database")
def test_corrupt_database_is_reported_not_silently_replaced(own):
    own.admin()
    own.stop()
    db = dbfile(own)
    with open(db, "r+b") as f:
        f.seek(0); f.write(b"THIS IS NOT A SQLITE FILE" * 10)
    for ext in ("-wal", "-shm"):
        if os.path.exists(db + ext):
            os.remove(db + ext)
    with pytest.raises(RuntimeError) as exc:
        own.start(timeout=40)
    assert "SQLite" in str(exc.value) or "database" in str(exc.value).lower(), exc.value
    with open(db, "rb") as f:  # the damaged file is neither deleted nor silently replaced by an empty one
        assert f.read(25) == b"THIS IS NOT A SQLITE FILE"


@pytest.mark.covers("SMTP.durability_ack", "BUG.QA-002")
@pytest.mark.parametrize("attempt", range(4))
def test_qa002_250_ok_means_message_is_already_stored(attempt):
    """QA-002: the server wrote '250 Mail accepted' BEFORE storing the message, so a crash right after the
    acknowledgement (kill -9) lost mail the client considered delivered."""
    s = Server().start()
    try:
        s.admin()
        c = socket.create_connection(("127.0.0.1", s.smtp_port), timeout=20)
        f = c.makefile("rwb")
        f.readline()

        def cmd(x):
            f.write(x); f.flush()
            line = f.readline()
            while line[3:4] == b"-":
                line = f.readline()
            return line
        cmd(b"EHLO x\r\n"); cmd(b"MAIL FROM:<a@a.test>\r\n"); cmd(b"RCPT TO:<b@b.test>\r\n"); cmd(b"DATA\r\n")
        assert cmd(b"Subject: durable\r\n\r\nbody\r\n.\r\n").startswith(b"250")
        s.stop(kill=True)  # the instant the acknowledgement is read
        con = sqlite3.connect(dbfile(s))
        assert con.execute("select count(*) from Messages where Subject = 'durable'").fetchone()[0] == 1
    finally:
        s.cleanup()


# ---------------------------------------------------------------------------------------------------------------------
# Refused and limiting cases (stage 11)
def reply(f, data):
    f.write(data); f.flush()
    line = f.readline()
    while line[3:4] == b"-":
        line = f.readline()
    return line


@pytest.mark.covers("SMTP.durability_ack", "RECOVERY.database_locked")
def test_mail_that_cannot_be_stored_gets_no_250(own):
    """The counterpart of QA-002: when the database refuses the message, the sender must hear about it and keep the mail."""
    admin = own.admin()
    send(own, make_message(subject="stored"))
    admin.wait_messages(1)
    con = sqlite3.connect(dbfile(own), timeout=20, isolation_level=None)
    con.execute("CREATE TRIGGER qa_refuse BEFORE INSERT ON Messages BEGIN SELECT RAISE(ABORT, 'qa: storage refused'); END")
    try:
        with own.smtp(timeout=90) as c:
            c.ehlo()
            c.mail("a@example.com"); c.rcpt("b@example.com")
            code, text = c.data(b"Subject: not stored\r\n\r\nbody\r\n")
            assert code == 451, (code, text)                     # S11-034: the connection was closed without a reply
            assert b"qa: storage" not in text, "the reply must not show the database error"
    finally:
        con.execute("DROP TRIGGER qa_refuse")
        con.close()
    assert [m["subject"] for m in admin.messages()["results"]] == ["stored"]
    send(own, make_message(subject="stored again"))
    assert admin.wait_messages(2)["results"][0]["subject"] == "stored again"


@pytest.mark.covers("RECOVERY.database_locked")
def test_writes_fail_with_an_error_while_the_database_is_locked_and_change_nothing(own):
    admin = own.admin()
    send(own, make_message(subject="locked delete"))
    mid = admin.wait_messages(1)["results"][0]["id"]
    con = sqlite3.connect(dbfile(own), timeout=1, isolation_level=None)
    con.execute("BEGIN IMMEDIATE")
    try:
        r = admin.delete(f"/api/Messages/{mid}", timeout=120)
        assert r.status_code >= 500, "a delete that could not be written must not be reported as done"
        assert "SqliteException" not in r.text and " at Huherko" not in r.text, r.text[:300]
    finally:
        con.execute("ROLLBACK")
        con.close()
    assert admin.get(f"/api/Messages/{mid}").status_code == 200
    assert admin.delete(f"/api/Messages/{mid}").status_code == 200, "after the lock is gone the same request works"
    assert admin.get(f"/api/Messages/{mid}").status_code == 404


@pytest.mark.covers("RECOVERY.smtp_interrupted_transfer")
@pytest.mark.parametrize("tail", [b"", b".", b".\r", b"\r\n", b"\r\n.", b"\r\n.\r", b"\n."], ids=["cut", "dot", "dot-cr", "crlf", "crlf-dot", "crlf-dot-cr", "lf-dot"])
def test_a_malformed_end_of_data_never_stores_the_message(srv, clean, tail):
    c = socket.create_connection(("127.0.0.1", srv.smtp_port), timeout=10)
    f = c.makefile("rwb")
    f.readline()
    for cmd in (b"EHLO x\r\n", b"MAIL FROM:<a@example.com>\r\n", b"RCPT TO:<b@example.com>\r\n", b"DATA\r\n"):
        assert reply(f, cmd)[:1] in b"23"
    f.write(b"Subject: incomplete\r\n\r\nhalf" + tail); f.flush()
    c.shutdown(socket.SHUT_WR)                                   # the client is gone: nothing more will come
    assert not f.readline().startswith(b"250")
    c.close()
    send(srv, make_message(subject="complete"))
    assert [m["subject"] for m in clean.wait_messages(1)["results"]] == ["complete"]


@pytest.mark.covers("RECOVERY.database_replaced")
def test_credentials_of_the_old_database_are_refused_by_a_new_one(own):
    """Sessions, tokens, passwords and message ids belong to the database, not to the process or the data folder."""
    admin = own.admin()
    admin.create_user("old-db-user")
    token = admin.create_token("old-db")
    send(own, make_message(subject="old"))
    mid = admin.wait_messages(1)["results"][0]["id"]
    own.stop()
    db = dbfile(own)
    for ext in ("", "-wal", "-shm"):
        if os.path.exists(db + ext):
            os.remove(db + ext)
    own.start()
    assert admin.get("/api/Messages").status_code == 401, "the cookie of the old administrator"
    fresh = own.admin()
    assert Api.bearer(own, token).get("/api/Messages").status_code == 401
    with pytest.raises(AssertionError, match="login old-db-user: 40"):
        Api.login(own, "old-db-user", "Tymczasowe-Haslo-Zielone-2026")
    assert fresh.get(f"/api/Messages/{mid}").status_code == 404


@pytest.mark.covers("RECOVERY.restart")
def test_restart_of_an_empty_instance_repeated_and_with_kill(own):
    for kill in (False, False, True, True):
        own.restart(kill=kill)
    admin = own.admin()                                          # the first administrator can still be created
    assert admin.messages()["rowCount"] == 0
    send(own, make_message(subject="first after restarts"))
    assert admin.wait_messages(1)["rowCount"] == 1
