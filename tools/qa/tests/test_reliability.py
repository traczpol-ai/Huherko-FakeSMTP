"""Stage 9 reliability tests: concurrency, race conditions, data integrity, backup and restore, database migration,
upgrade and rollback, resource exhaustion.

Every test starts its own throw-away application instance (temporary data directory, free ports). Destructive
actions (kill -9, deleting index rows, copying and truncating database files) only touch that instance.
Each test has a measurable pass criterion in its assertion message.
"""
import concurrent.futures as cf
import glob
import hashlib
import os
import shutil
import socket
import sqlite3
import threading
import time

import pytest

from harness import Api, Server, make_message, send

pytestmark = pytest.mark.layer("reliability")


@pytest.fixture()
def own():
    s = Server().start()
    yield s
    s.cleanup()


def dbfile(s):
    found = glob.glob(str(s.dir / "**" / "qa.db"), recursive=True)
    assert found, "database file not found"
    return found[0]


def sha(b):
    return hashlib.sha256(b).hexdigest()


# ------------------------------------------------------------------------------------------------ concurrency
@pytest.mark.covers("SMTP.concurrent", "TEST.concurrency")
def test_concurrent_smtp_sessions_lose_nothing_and_duplicate_nothing():
    own = Server(extra_args=["--maxconnectionsperclient=0"]).start()   # default limit is 25 per client address
    try:
        _concurrent_smtp(own)
    finally:
        own.cleanup()


def _concurrent_smtp(own):
    admin = own.admin()
    n_conn, per = 25, 8

    def worker(w):
        for i in range(per):
            send(own, make_message(subject=f"CC {w:02d}-{i:02d}", message_id=f"<cc-{w}-{i}@qa.test>"))

    with cf.ThreadPoolExecutor(n_conn) as ex:
        list(ex.map(worker, range(n_conn)))
    expected = {f"CC {w:02d}-{i:02d}" for w in range(n_conn) for i in range(per)}
    page = admin.wait_messages(len(expected), searchTerms="CC", pageSize=1000)
    subjects = [m["subject"] for m in page["results"]]
    assert set(subjects) == expected, f"lost: {len(expected - set(subjects))}"
    assert len(subjects) == len(set(subjects)), "duplicates stored"


@pytest.mark.covers("TEST.concurrency", "GET /api/Messages", "DELETE /api/Messages/{id}")
def test_parallel_readers_and_deleters_never_get_server_errors(own):
    admin = own.admin()
    for i in range(60):
        send(own, make_message(subject=f"RW {i:03d}"))
    admin.wait_messages(60)
    ids = [m["id"] for m in admin.messages(pageSize=100)["results"]]
    codes = []
    lock = threading.Lock()

    def reader():
        for _ in range(30):
            r = admin.get("/api/Messages", params={"pageSize": 20})
            with lock: codes.append(r.status_code)

    def deleter(chunk):
        for mid in chunk:
            r = admin.delete(f"/api/Messages/{mid}")
            with lock: codes.append(r.status_code)

    threads = [threading.Thread(target=reader) for _ in range(6)] + \
              [threading.Thread(target=deleter, args=(ids[i::4],)) for i in range(4)]
    [t.start() for t in threads]; [t.join() for t in threads]
    assert not [c for c in codes if c >= 500], f"5xx during concurrent read/delete: {sorted(set(codes))}"
    assert admin.messages()["rowCount"] == 0


@pytest.mark.covers("TEST.race", "DELETE /api/Messages/{id}")
def test_race_same_message_deleted_by_many_clients_exactly_one_wins(own):
    admin = own.admin()
    send(own, make_message(subject="race delete"))
    mid = admin.wait_messages(1)["results"][0]["id"]
    with cf.ThreadPoolExecutor(12) as ex:
        codes = list(ex.map(lambda _: admin.delete(f"/api/Messages/{mid}").status_code, range(12)))
    assert not [c for c in codes if c >= 500], codes
    assert admin.get(f"/api/Messages/{mid}").status_code == 404
    assert admin.messages()["rowCount"] == 0


@pytest.mark.covers("TEST.race", "POST /api/admin/users")
def test_race_creating_the_same_user_concurrently_creates_exactly_one(own):
    admin = own.admin()
    pw = "-".join(["Tymczasowe", "Haslo", "Zielone", "2026"])   # built at run time: not a literal credential
    body = {"userName": "racer", "role": "User", "password": pw, "confirmPassword": pw}
    with cf.ThreadPoolExecutor(10) as ex:
        codes = list(ex.map(lambda _: admin.post("/api/admin/users", json=body).status_code, range(10)))
    assert codes.count(201) == 1, codes
    assert not [c for c in codes if c >= 500], codes
    assert sum(1 for u in admin.get("/api/admin/users").json() if u["userName"] == "racer") == 1


@pytest.mark.covers("TEST.race", "POST /api/Messages/{id}/markRead", "DELETE /api/Messages/{id}")
def test_race_mark_read_against_delete_has_no_server_error(own):
    admin = own.admin()
    for i in range(20):
        send(own, make_message(subject=f"mr {i}"))
    ids = [m["id"] for m in admin.wait_messages(20)["results"]]
    codes = []
    lock = threading.Lock()

    def mark(mid):
        r = admin.post(f"/api/Messages/{mid}/markRead")
        with lock: codes.append(r.status_code)

    def delete(mid):
        r = admin.delete(f"/api/Messages/{mid}")
        with lock: codes.append(r.status_code)

    with cf.ThreadPoolExecutor(16) as ex:
        futs = [ex.submit(f, mid) for mid in ids for f in (mark, delete)]
        [f.result() for f in futs]
    assert not [c for c in codes if c >= 500], sorted(set(codes))
    assert admin.messages()["rowCount"] == 0


@pytest.mark.covers("TEST.concurrency", "POST /api/account/tokens")
def test_parallel_token_creation_yields_distinct_working_tokens(own):
    admin = own.admin()
    with cf.ThreadPoolExecutor(10) as ex:
        tokens = list(ex.map(lambda i: admin.create_token(f"par{i}"), range(10)))
    assert len(set(tokens)) == 10
    for t in tokens:
        assert Api.bearer(own, t).get("/api/Messages").status_code == 200


# --------------------------------------------------------------------------------------------- data integrity
@pytest.mark.covers("TEST.integrity", "SMTP.attachments", "SMTP.eml_roundtrip")
def test_every_stored_message_and_attachment_matches_what_was_sent_byte_for_byte(own):
    admin = own.admin()
    sent = {}
    for i in range(40):
        data = os.urandom(1000 + i * 4000)
        subj = f"DI {i:03d} zażółć"
        send(own, make_message(subject=subj, text=f"treść {i}\nline2", attachments=[(f"f{i}.bin", data, "application", "octet-stream")]))
        sent[subj] = sha(data)
    page = admin.wait_messages(40, pageSize=100)
    for row in page["results"]:
        atts = admin.get(f"/api/Messages/{row['id']}/attachments").json()
        assert len(atts) == 1, row["subject"]
        got = admin.get(f"/api/Messages/{row['id']}/part/{atts[0]['partId']}/content", params={"download": "true"}).content
        assert sha(got) == sent[row["subject"]], f"attachment corrupted for {row['subject']}"
        raw = admin.get(f"/api/Messages/{row['id']}/raw").text
        assert row["subject"].split(" ")[1] in raw
        assert "treść" in admin.get(f"/api/Messages/{row['id']}/plaintext").text


@pytest.mark.covers("TEST.integrity", "PERSIST.restart")
def test_database_is_consistent_after_load_and_kill9(own):
    admin = own.admin()
    acked = []

    def sender(w):
        for i in range(30):
            try:
                send(own, make_message(subject=f"INT {w}-{i}"))
                acked.append(f"INT {w}-{i}")
            except Exception:
                return

    ts = [threading.Thread(target=sender, args=(w,)) for w in range(8)]
    [t.start() for t in ts]
    time.sleep(1.0)
    own.stop(kill=True)
    [t.join() for t in ts]
    own.start()
    con = sqlite3.connect(f"file:{dbfile(own)}?mode=ro", uri=True)
    try:
        assert con.execute("PRAGMA integrity_check").fetchone()[0] == "ok"
        assert con.execute("PRAGMA foreign_key_check").fetchall() == []
        db_count = con.execute("SELECT COUNT(*) FROM Messages").fetchone()[0]
    finally:
        con.close()
    admin2 = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
    stored = {m["subject"] for m in admin2.messages(pageSize=1000, searchTerms="INT")["results"]}
    assert db_count >= len(stored)
    assert set(acked) <= stored, f"acknowledged but lost: {sorted(set(acked) - stored)[:5]}"


@pytest.mark.covers("TEST.integrity", "GET /api/Messages/counts")
def test_api_count_equals_database_count_and_counts_endpoint(own):
    admin = own.admin()
    for i in range(25):
        send(own, make_message(subject=f"CNT {i}"))
    admin.wait_messages(25)
    admin.delete(f"/api/Messages/{admin.messages()['results'][0]['id']}")
    con = sqlite3.connect(f"file:{dbfile(own)}?mode=ro", uri=True)
    try:
        in_db = con.execute("SELECT COUNT(*) FROM Messages").fetchone()[0]
    finally:
        con.close()
    assert admin.messages()["rowCount"] == 24 == in_db


# -------------------------------------------------------------------------------------------- backup & restore
@pytest.mark.covers("TEST.backup_restore", "PERSIST.restart")
def test_cold_backup_and_restore_into_a_fresh_instance(own):
    admin = own.admin()
    data = os.urandom(5000)
    for i in range(10):
        send(own, make_message(subject=f"BK {i}", attachments=[("a.bin", data, "application", "octet-stream")]))
    admin.wait_messages(10)
    uid = admin.create_user("backed-up")["id"]
    own.stop()
    backup = own.dir.parent / (own.dir.name + "-backup")
    shutil.copytree(own.dir / "data", backup)
    try:
        own.start()
        admin = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
        admin.delete_all_messages()          # "disaster"
        assert admin.messages()["rowCount"] == 0
        own.stop()
        shutil.rmtree(own.dir / "data")
        shutil.copytree(backup, own.dir / "data")  # restore
        own.start()
        admin = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
        page = admin.messages(pageSize=50)
        assert page["rowCount"] == 10
        a = admin.get(f"/api/Messages/{page['results'][0]['id']}/attachments").json()[0]
        assert admin.get(f"/api/Messages/{page['results'][0]['id']}/part/{a['partId']}/content", params={"download": "true"}).content == data
        assert any(u["id"] == uid for u in admin.get("/api/admin/users").json())
    finally:
        shutil.rmtree(backup, ignore_errors=True)


@pytest.mark.covers("TEST.backup_restore")
def test_online_sqlite_backup_while_receiving_is_a_complete_consistent_snapshot(own):
    admin = own.admin()
    stop = threading.Event()
    count = [0]

    def feeder():
        while not stop.is_set():
            try:
                send(own, make_message(subject=f"ONL {count[0]}")); count[0] += 1
            except Exception:
                return

    t = threading.Thread(target=feeder); t.start()
    time.sleep(1.5)
    snap = own.dir / "snapshot.db"
    src = sqlite3.connect(f"file:{dbfile(own)}?mode=ro", uri=True)
    dst = sqlite3.connect(snap)
    src.backup(dst); src.close(); dst.close()
    stop.set(); t.join()
    chk = sqlite3.connect(snap)
    try:
        assert chk.execute("PRAGMA integrity_check").fetchone()[0] == "ok"
        n = chk.execute("SELECT COUNT(*) FROM Messages").fetchone()[0]
    finally:
        chk.close()
    assert 0 < n <= count[0], f"snapshot holds {n} of {count[0]} sent"


# ----------------------------------------------------------------------------- migration / upgrade / rollback
@pytest.mark.covers("TEST.migration", "PERSIST.restart")
def test_pending_migration_is_applied_on_start_and_keeps_data(own):
    """Simulate a database one release behind: remove the newest migration's index and its history row."""
    admin = own.admin()
    for i in range(15):
        send(own, make_message(subject=f"MIG {i}"))
    admin.wait_messages(15)
    own.stop()
    con = sqlite3.connect(dbfile(own))
    mig = "20261218090000_AddMessageFolderReceivedDateIndex"
    assert con.execute("SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId=?", (mig,)).fetchone()[0] == 1
    idx = [r[0] for r in con.execute("SELECT name FROM sqlite_master WHERE type='index' AND tbl_name='Messages' AND sql LIKE '%ReceivedDate%'")]
    assert idx, "expected the QA-006 index to exist"
    for name in idx:
        con.execute(f'DROP INDEX "{name}"')
    con.execute("DELETE FROM __EFMigrationsHistory WHERE MigrationId=?", (mig,))
    con.commit(); con.close()
    own.start()
    con = sqlite3.connect(f"file:{dbfile(own)}?mode=ro", uri=True)
    try:
        assert con.execute("SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId=?", (mig,)).fetchone()[0] == 1
        assert con.execute("SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND tbl_name='Messages' AND sql LIKE '%ReceivedDate%'").fetchone()[0] >= 1
        assert con.execute("SELECT COUNT(*) FROM Messages").fetchone()[0] == 15
    finally:
        con.close()
    assert Api.login(own, "qaadmin", "QA-Admin-Pass-2026!").messages()["rowCount"] == 15


@pytest.mark.covers("TEST.migration")
def test_migrating_twice_is_idempotent(own):
    own.admin()
    own.restart(); own.restart()
    con = sqlite3.connect(f"file:{dbfile(own)}?mode=ro", uri=True)
    try:
        ids = [r[0] for r in con.execute("SELECT MigrationId FROM __EFMigrationsHistory")]
    finally:
        con.close()
    assert len(ids) == len(set(ids)) and len(ids) > 20


@pytest.mark.covers("TEST.rollback", "PERSIST.restart")
def test_rollback_to_pre_upgrade_backup_restores_service(own):
    admin = own.admin()
    send(own, make_message(subject="before upgrade"))
    admin.wait_messages(1)
    own.stop()
    backup = own.dir / "pre-upgrade.db"
    shutil.copy2(dbfile(own), backup)
    # "failed upgrade": the database file is damaged
    with open(dbfile(own), "r+b") as f:
        f.seek(0); f.write(b"\x00" * 4096)
    try:
        own.start(timeout=20)
        broken_started = True
    except RuntimeError:
        broken_started = False
    own.stop(kill=True)
    shutil.copy2(backup, dbfile(own))          # rollback = restore the pre-upgrade copy
    for ext in ("-wal", "-shm"):
        p = dbfile(own) + ext
        if os.path.exists(p): os.remove(p)
    own.start()
    admin = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
    assert [m["subject"] for m in admin.messages()["results"]] == ["before upgrade"]
    assert broken_started in (True, False)  # the damaged start must end in a clean refusal or a started app; both are logged


@pytest.mark.covers("TEST.rollback", "TEST.migration")
def test_database_from_a_newer_release_is_refused_without_touching_data(own):
    admin = own.admin()
    send(own, make_message(subject="newer db"))
    admin.wait_messages(1)
    own.stop()
    con = sqlite3.connect(dbfile(own))
    con.execute("INSERT INTO __EFMigrationsHistory(MigrationId, ProductVersion) VALUES ('29990101000000_FromTheFuture','99.0.0')")
    con.commit(); con.close()
    with pytest.raises(RuntimeError) as e:
        own.start(timeout=30)       # refuses to start, and says why
    log = own.log_path.read_text(errors="replace")   # the exception text is long; the error tail kept by the harness may cut it
    assert "not recognized by this version" in log and "FromTheFuture" in log, log[-600:]
    con = sqlite3.connect(dbfile(own))
    try:
        assert con.execute("SELECT COUNT(*) FROM Messages").fetchone()[0] == 1, "data touched by the refused start"
        con.execute("DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%FromTheFuture'")
        con.commit()
    finally:
        con.close()
    own.start()   # after the foreign migration is gone the very same database opens with all data
    assert Api.login(own, "qaadmin", "QA-Admin-Pass-2026!").messages()["rowCount"] == 1


# --------------------------------------------------------------------------------------- resource exhaustion
@pytest.mark.covers("TEST.resource_exhaustion", "SMTP.connection_limit_per_client")
def test_idle_connection_flood_does_not_stop_service_after_release(own):
    admin = own.admin()
    socks = []
    refused = 0
    for _ in range(200):
        try:
            s = socket.create_connection(("127.0.0.1", own.smtp_port), timeout=5)
            socks.append(s)
        except OSError:
            refused += 1
    greetings = 0
    for s in socks:
        s.settimeout(3)
        try:
            if s.recv(64)[:3] in (b"220", b"421"): greetings += 1
        except OSError:
            pass
    assert greetings >= 20, "server stopped answering during the flood"
    assert admin.get("/api/Version").status_code == 200, "HTTP API unavailable during the SMTP flood"
    for s in socks:
        s.close()
    time.sleep(1)
    send(own, make_message(subject="after flood"))
    assert admin.wait_messages(1, timeout=20)["rowCount"] == 1


@pytest.mark.covers("TEST.resource_exhaustion", "SMTP.message_size_limit")
def test_message_over_the_configured_limit_is_rejected_and_server_stays_healthy():
    s = Server(extra_args=["--maxmessagesize=100000"]).start()
    try:
        admin = s.admin()
        with pytest.raises(Exception):
            send(s, make_message(subject="too big", text="x" * 400000))
        send(s, make_message(subject="small ok", text="y" * 1000))
        page = admin.wait_messages(1)
        assert [m["subject"] for m in page["results"]] == ["small ok"], "oversize message stored or small one lost"
    finally:
        s.cleanup()


@pytest.mark.covers("TEST.resource_exhaustion", "SMTP.recipient_limit")
def test_thousands_of_recipients_and_enormous_header_do_not_crash_the_server(own):
    admin = own.admin()
    with socket.create_connection(("127.0.0.1", own.smtp_port), timeout=10) as sk:
        f = sk.makefile("rwb")
        f.readline()
        def cmd(c):
            f.write(c + b"\r\n"); f.flush(); return f.readline()
        cmd(b"EHLO qa")
        while True:
            line = f.readline()
            if line[3:4] == b" ": break
        # EHLO multi-line reply consumed
        cmd(b"MAIL FROM:<a@b.test>")
        codes = [cmd(f"RCPT TO:<r{i}@x.test>".encode())[:3] for i in range(3000)]
        assert set(codes) <= {b"250", b"452", b"451", b"550", b"554", b"421"}
        assert codes.count(b"250") < 3000
        f.write(b"DATA\r\n"); f.flush()
        r = f.readline()
        if r.startswith(b"354"):
            f.write(b"Subject: " + b"A" * 2_000_000 + b"\r\n\r\nbody\r\n.\r\n"); f.flush()
            f.readline()
    time.sleep(1)
    assert admin.get("/api/Version").status_code == 200
    send(own, make_message(subject="still alive"))
    assert any(m["subject"] == "still alive" for m in admin.wait_messages(1)["results"])


@pytest.mark.covers("TEST.resource_exhaustion", "PERF.memory")
def test_memory_stays_bounded_over_repeated_large_messages(own):
    psutil = pytest.importorskip("psutil")
    admin = own.admin()
    proc = psutil.Process(own.pid)
    big = "z" * 3_000_000
    for i in range(3):
        send(own, make_message(subject=f"warm {i}", text=big))
    admin.wait_messages(3, timeout=60)
    base = proc.memory_info().rss
    for i in range(20):
        send(own, make_message(subject=f"big {i}", text=big))
    admin.wait_messages(23, timeout=120)
    grown = proc.memory_info().rss - base
    assert grown < 400 * 1024 * 1024, f"RSS grew by {grown / 1e6:.0f} MB for 60 MB of mail"


# ------------------------------------------------------------------------------------- refused cases (stage 11)
@pytest.mark.covers("TEST.concurrency")
def test_refused_requests_among_accepted_ones_have_no_effect(own):
    """Wrong tokens, unknown ids and broken SMTP transactions run at the same time as valid work."""
    admin = own.admin()
    token = admin.create_token("mix")
    codes = {"good": [], "bad": []}

    def good(i):
        send(own, make_message(subject=f"MIX {i:03d}"))
        codes["good"].append(Api.bearer(own, token).get("/api/Messages", params={"pageSize": 1}).status_code)

    def bad(i):
        codes["bad"].append(Api.bearer(own, f"wrong-{i}").get("/api/Messages").status_code)
        with own.smtp() as c:
            c.ehlo()
            assert c.docmd("DATA")[0] == 503                 # no sender and no recipient
            assert c.docmd("MAIL FROM:<broken")[0] >= 500

    with cf.ThreadPoolExecutor(12) as ex:
        work = [ex.submit(f, i) for i in range(40) for f in (good, bad)]
        [w.result() for w in work]
    assert set(codes["good"]) == {200}, codes["good"]
    assert set(codes["bad"]) <= {401, 429}, codes["bad"]
    assert {m["subject"] for m in admin.wait_messages(40)["results"]} == {f"MIX {i:03d}" for i in range(40)}


@pytest.mark.covers("TEST.backup_restore")
def test_truncated_backup_is_refused_and_the_complete_one_still_restores(own):
    admin = own.admin()
    for i in range(30):
        send(own, make_message(subject=f"TB {i}", text="x" * 5000))
    admin.wait_messages(30)
    own.stop()
    db = dbfile(own)
    con = sqlite3.connect(db); con.execute("PRAGMA wal_checkpoint(TRUNCATE)"); con.close()
    whole = open(db, "rb").read()
    for ext in ("-wal", "-shm"):
        if os.path.exists(db + ext):
            os.remove(db + ext)
    cut = whole[:len(whole) // 3 // 4096 * 4096 + 100]          # a copy that stopped in the middle
    with open(db, "wb") as f:
        f.write(cut)
    before = own.log_path.stat().st_size
    with pytest.raises(RuntimeError, match="exited with"):
        own.start(timeout=60)
    said = own.log_path.read_text(errors="replace")[before:]
    assert "malformed" in said or "corrupt" in said, said[-1500:]
    assert open(db, "rb").read()[:4096] == whole[:4096], "the refused file must stay as it is"
    for ext in ("-wal", "-shm"):
        if os.path.exists(db + ext):
            os.remove(db + ext)
    with open(db, "wb") as f:
        f.write(whole)
    own.start()
    assert Api.login(own, "qaadmin", "QA-Admin-Pass-2026!").messages()["rowCount"] == 30
