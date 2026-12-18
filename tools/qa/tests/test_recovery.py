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
