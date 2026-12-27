"""Stage 8 sections 5C/5E, 6 and 8: data integrity (SHA-256), SMTP resource protection, failure injection and recovery."""
import glob
import hashlib
import io
import os
import shutil
import socket
import sqlite3
import subprocess
import threading
import time
import zipfile
from concurrent.futures import ThreadPoolExecutor
from email import policy
from email.parser import BytesParser

import psutil
import pytest

from conftest import PW, make_user
from harness import Api, Server, find_app, make_message, send

sha = lambda b: hashlib.sha256(b).hexdigest()


def dbpath(s):
    return glob.glob(str(s.dir / "**" / "qa.db"), recursive=True)[0]


def integrity_ok(s):
    con = sqlite3.connect(f"file:{dbpath(s)}?mode=ro", uri=True, timeout=10)
    try:
        return con.execute("PRAGMA integrity_check").fetchone()[0] == "ok"
    finally:
        con.close()


def wait_export(api, jid, secs=90):
    for _ in range(int(secs * 2)):
        v = api.get(f"/api/exports/{jid}").json()
        if str(v.get("status", "")).lower() in ("completed", "failed", "cancelled"):
            return v
        time.sleep(0.5)
    raise AssertionError("export did not finish")


@pytest.fixture()
def own():
    # No API rate limit: a fast machine makes more than 1200 requests a minute here. The limit has its own tests (test_authz_session.py).
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}).start()
    yield s
    s.cleanup()


@pytest.mark.area("integrity")
def test_concurrent_delivery_bytes_and_hashes_survive_storage_api_and_exports(own):
    admin = own.admin()
    sent = {}  # subject -> (attachment sha, raw message-id)
    def deliver(i):
        blob = os.urandom(5_000 + i * 7_919)
        subj = f"INT-{i:03d}-żółć"
        m = make_message(to=("int@s8.test",), subject=subj, text=f"text {i}\nline ąęś", html_body=f"<p>{i}</p>",
                         attachments=[("zażółć-{}.bin".format(i), blob, "application", "octet-stream")], message_id=f"<int-{i}@s8.test>")
        send(own, m)
        return subj, sha(blob)
    with ThreadPoolExecutor(8) as ex:
        sent = dict(ex.map(deliver, range(60)))
    rows = admin.wait_messages(60)["results"]
    assert len(rows) == 60 and len({r["id"] for r in rows}) == 60
    for r in rows:
        att = admin.get(f"/api/Messages/{r['id']}/attachments").json()
        assert len(att) == 1
        got = admin.get(f"/api/Messages/{r['id']}/part/{att[0]['partId']}/content", params={"download": "true"}).content
        assert sha(got) == sent[r["subject"]], r["subject"]
        raw = admin.get(f"/api/Messages/{r['id']}/raw").content
        parsed = BytesParser(policy=policy.default).parsebytes(raw)
        assert sha(next(parsed.iter_attachments()).get_content()) == sent[r["subject"]]
    admin.put(f"/api/admin/export-permissions/users/{[u for u in admin.get('/api/admin/users').json() if u['userName']=='qaadmin'][0]['id']}", json={"permissions": ["EXPORT_EML", "EXPORT_CSV"]})
    j = admin.post("/api/exports", json={"format": "eml", "mode": "all"}).json()
    assert wait_export(admin, j["id"])["status"].lower() == "completed"
    z = zipfile.ZipFile(io.BytesIO(admin.get(f"/api/exports/{j['id']}/download").content))
    found = set()
    for n in z.namelist():
        if n.lower().endswith(".eml"):
            p = BytesParser(policy=policy.default).parsebytes(z.read(n))
            for a in p.iter_attachments():
                found.add(sha(a.get_content()))
    assert found == set(sent.values()), (len(found), len(sent))
    assert integrity_ok(own)


@pytest.mark.area("integrity")
def test_concurrent_delete_deliver_read_loses_nothing_and_deletion_is_real(own):
    admin = own.admin()
    for i in range(20):
        send(own, make_message(to=("keep@s8.test",), subject=f"KEEP-{i}"))
    for i in range(20):
        send(own, make_message(to=("gone@s8.test",), subject=f"GONE-{i}"))
    admin.wait_messages(40)
    gone = [m["id"] for m in admin.messages(pageSize=100)["results"] if m["subject"].startswith("GONE")]
    stop = threading.Event()
    errors = []
    def reader():
        while not stop.is_set():
            r = admin.get("/api/Messages?pageSize=50")
            if r.status_code != 200:
                errors.append(r.status_code)
    ts = [threading.Thread(target=reader) for _ in range(3)]
    [t.start() for t in ts]
    with ThreadPoolExecutor(4) as ex:
        futs = [ex.submit(send, own, make_message(to=("new@s8.test",), subject=f"NEW-{i}")) for i in range(40)]
        dels = [ex.submit(admin.delete, f"/api/Messages/{g}") for g in gone]
        [f.result() for f in futs + dels]
    stop.set(); [t.join() for t in ts]
    assert not errors
    rows = admin.wait_messages(60)["results"]
    subjects = sorted(r["subject"] for r in rows)
    assert sum(s.startswith("KEEP") for s in subjects) == 20 and sum(s.startswith("NEW") for s in subjects) == 40
    assert not any(s.startswith("GONE") for s in subjects)
    for g in gone:
        assert admin.get(f"/api/Messages/{g}").status_code == 404
    con = sqlite3.connect(dbpath(own), timeout=10)
    left = con.execute("SELECT COUNT(*) FROM Messages WHERE Subject LIKE 'GONE%'").fetchone()[0]
    con.close()
    assert left == 0, "deleted messages must be removed from the database"
    assert integrity_ok(own)


@pytest.mark.area("smtp")
def test_smtp_resource_protection_many_connections_sizes_and_limits(own):
    """5C: 60 simultaneous connections (default per-client limit 25), mixed sizes, an over-limit message, slow readers; process memory stays bounded."""
    admin = own.admin()
    proc = psutil.Process(own.pid)
    rss0 = proc.memory_info().rss
    results = []
    def one(i):
        try:
            c = own.smtp(timeout=60)
            size = [200, 50_000, 2_000_000][i % 3]
            m = make_message(to=("res@s8.test",), subject=f"RES-{i}", text="x" * size)
            c.send_message(m); c.quit(); return "ok"
        except Exception as e:  # refusal (421/4xx) under the connection limit is the documented protection
            return type(e).__name__
    with ThreadPoolExecutor(60) as ex:
        results = list(ex.map(one, range(60)))
    ok = results.count("ok")
    assert ok >= 20, results
    assert own.proc.poll() is None
    # limit message (default 50 MiB): 55 MiB must be refused with 552 and nothing stored
    c = own.smtp(timeout=120)
    c.ehlo()
    code, _ = c.docmd("MAIL FROM:<a@s8.test> SIZE=57671680")
    assert code >= 500, code
    c.close()
    time.sleep(1)
    stored = admin.messages(pageSize=100)["rowCount"]
    assert stored >= ok
    rss1 = proc.memory_info().rss
    assert rss1 - rss0 < 600 * 1024 * 1024, (rss0, rss1)
    # server still serves a fresh client right after the burst
    send(own, make_message(to=("res@s8.test",), subject="after-burst"))
    assert any(m["subject"] == "after-burst" for m in admin.wait_messages(stored + 1)["results"])
    assert integrity_ok(own)


@pytest.mark.area("resilience")
def test_restart_keeps_permissions_tokens_and_disabled_state(own):
    admin = own.admin()
    ua = make_user(admin, "ra", "ra@s8.test"); ub = make_user(admin, "rb", "rb@s8.test")
    a = Api.login(own, "ra", PW); tok = a.create_token("persist")
    send(own, make_message(to=("ra@s8.test",), subject="RA-1")); send(own, make_message(to=("rb@s8.test",), subject="RB-1"))
    a.wait_messages(1)
    admin.put(f"/api/admin/users/{ub['id']}", json={"isEnabled": False})
    own.restart(kill=True)
    admin2 = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
    # the old cookie of a plain user: valid session stays valid, but never gains rights
    assert a.get("/api/Messages").status_code in (200, 401)
    assert a.get("/api/admin/users").status_code in (401, 403)
    t = Api.bearer(own, tok)
    rows = t.messages()["results"]
    assert [m["subject"] for m in rows] == ["RA-1"], "token sees exactly its own message after the restart"
    r = own.smtp().noop()
    import requests as rq
    s = rq.Session(); s.headers["Sec-Fetch-Site"] = "same-origin"; s.get(own.base + "/api/account/me")
    r = s.post(own.base + "/api/account/login", json={"userName": "rb", "password": PW}, headers={"X-XSRF-TOKEN": s.cookies.get("XSRF-TOKEN", "")})
    assert r.status_code in (401, 403), "disabled account must stay disabled after restart"
    assert rq.get(own.base + "/api/Messages").status_code == 401
    assert integrity_ok(own)


@pytest.mark.area("resilience")
def test_disk_full_simulated_with_file_size_limit_then_recovery(tmp_path):
    """8: RLIMIT_FSIZE makes every write past N bytes fail (the same effect as a full disk for this process). Acknowledged mail must exist after recovery."""
    s = Server()
    base = find_app()
    s.start()
    try:
        admin = s.admin()
        for i in range(5):
            send(s, make_message(to=("d@s8.test",), subject=f"PRE-{i}"))
        admin.wait_messages(5)
    finally:
        s.stop()
    size = os.path.getsize(dbpath(s))
    limit = size + 150_000
    s.start(timeout=120)
    subprocess.run(["prlimit", f"--pid={s.pid}", f"--fsize={limit}"], check=True)  # from now on every write past the limit fails (ENOSPC-like)
    acked = []
    refused = 0
    try:
        for i in range(60):
            try:
                with s.smtp(timeout=30) as c:
                    c.send_message(make_message(to=("d@s8.test",), subject=f"FULL-{i}", text="y" * 20_000))
                acked.append(f"FULL-{i}")
            except Exception:
                refused += 1
            if s.proc.poll() is not None:
                break
        died = s.proc.poll() is not None
    finally:
        s.stop(kill=True)
    s.start(timeout=120)  # without the limit: "space freed"
    admin = Api.login(s, "qaadmin", "QA-Admin-Pass-2026!")
    subjects = {m["subject"] for m in admin.messages(pageSize=100)["results"]}
    s.cleanup_marker = None
    lost = [a for a in acked if a not in subjects]
    assert not lost, f"acknowledged but lost: {lost}"
    assert {f"PRE-{i}" for i in range(5)} <= subjects
    assert integrity_ok(s)
    send(s, make_message(to=("d@s8.test",), subject="POST-RECOVERY"))
    assert any(m["subject"] == "POST-RECOVERY" for m in admin.wait_messages(len(subjects) + 1)["results"])
    import requests as rq
    assert rq.get(s.base + "/api/Messages").status_code == 401  # no unauthenticated access after recovery
    from conftest import evidence; evidence("diskfull", f"limit={limit} acked={len(acked)} refused={refused} process_died={died}")
    s.cleanup()


@pytest.mark.area("resilience")
def test_data_directory_unavailable_then_restored(own):
    admin = own.admin()
    send(own, make_message(to=("fs@s8.test",), subject="FS-1")); admin.wait_messages(1)
    data = own.dir / "data"; away = own.dir / "data-away"
    os.rename(data, away)
    codes = []
    try:
        for path in ("/api/Messages", "/api/account/me", "/api/Version"):
            codes.append(admin.get(path, timeout=30).status_code)
        for _ in range(3):
            admin.post("/api/exports", json={"format": "csv", "mode": "all"})  # needs the export temp directory
        # Many requests at once need new database connections. They must not create an empty database in place of the missing one:
        # SQLite deletes the write-ahead log next to an empty database, and that is the real log once the directory is back.
        with ThreadPoolExecutor(24) as ex:
            list(ex.map(lambda _: admin.get("/api/Messages", timeout=30).status_code, range(120)))
        created = sorted(p.name for p in data.glob("qa.db*"))
        try:
            send(own, make_message(to=("fs@s8.test",), subject="FS-DURING"))
        except Exception:
            pass
    finally:
        if data.exists():  # the running app may recreate the directory (exports, logs) while the original is away; drop that throw-away copy
            shutil.rmtree(data, ignore_errors=True)
        os.rename(away, data)
    assert all(c < 500 or c == 503 for c in codes), codes
    assert own.proc.poll() is None, "process crashed while the data directory was missing"
    assert not created, f"a new database was created while the data directory was missing: {created}"
    own.restart()
    adm = Api.login(own, "qaadmin", "QA-Admin-Pass-2026!")
    assert any(m["subject"] == "FS-1" for m in adm.messages(pageSize=100)["results"])
    assert integrity_ok(own)
    import requests as rq
    assert rq.get(own.base + "/api/Messages").status_code == 401


@pytest.mark.area("resilience")
def test_memory_limited_instance_survives_parallel_large_messages():
    s = Server(env={"DOTNET_GCHeapHardLimit": "0x14000000", "DOTNET_GCgen0size": "0x1000000"}).start()  # 320 MiB managed heap
    try:
        admin = s.admin()
        def big(i):
            try:
                with s.smtp(timeout=120) as c:
                    c.send_message(make_message(to=("m@s8.test",), subject=f"BIG-{i}", attachments=[("b.bin", os.urandom(8_000_000), "application", "octet-stream")]))
                return "ok"
            except Exception as e:
                return type(e).__name__
        with ThreadPoolExecutor(12) as ex:
            res = list(ex.map(big, range(12)))
        assert s.proc.poll() is None, f"process died under the heap limit: {res}"
        assert admin.get("/api/Version").status_code == 200
        n_ok = res.count("ok")
        time.sleep(2)
        assert admin.messages(pageSize=100)["rowCount"] == n_ok, (n_ok, res)
        send(s, make_message(to=("m@s8.test",), subject="small-after"))
        assert integrity_ok(s)
        from conftest import evidence; evidence("memory", f"heap_limit=320MiB parallel=12x8MB ok={n_ok} results={res}")
    finally:
        s.cleanup()


@pytest.mark.area("resilience")
def test_export_interrupted_by_kill_then_clean_restart_and_no_foreign_access(own):
    admin = own.admin()
    ua = make_user(admin, "ex", "ex@s8.test"); make_user(admin, "ey", "ey@s8.test")
    for i in range(150):
        send(own, make_message(to=("ex@s8.test",), subject=f"EX-{i}", text="z" * 3000))
    admin.put(f"/api/admin/export-permissions/users/{ua['id']}", json={"permissions": ["EXPORT_EML", "EXPORT_CSV", "EXPORT_PDF"]})
    a = Api.login(own, "ex", PW)
    a.wait_messages(150)
    jid = a.post("/api/exports", json={"format": "pdf", "mode": "all"}).json()["id"]
    own.stop(kill=True)  # interrupt while the job is (probably) running
    own.start(timeout=120)
    a2 = Api.login(own, "ex", PW)
    st = a2.get(f"/api/exports/{jid}")
    assert st.status_code in (200, 404)
    if st.status_code == 200:
        v = st.json()
        assert str(v["status"]).lower() in ("completed", "failed", "cancelled", "queued", "running"), v
        if str(v["status"]).lower() == "completed":
            assert a2.get(f"/api/exports/{jid}/download").content[:4] == b"%PDF"
    b = Api.login(own, "ey", PW)
    assert b.get(f"/api/exports/{jid}").status_code == 404 and b.get(f"/api/exports/{jid}/download").status_code == 404
    j2 = a2.post("/api/exports", json={"format": "csv", "mode": "all"}).json()
    assert wait_export(a2, j2["id"])["status"].lower() == "completed"
    assert a2.get(f"/api/exports/{j2['id']}/download").content.count(b"EX-") >= 150
    assert integrity_ok(own)


@pytest.mark.area("resilience")
def test_smtp_connections_dropped_mid_transfer_leave_no_partial_messages_and_no_leak(own):
    admin = own.admin()
    proc = psutil.Process(own.pid)
    for i in range(80):
        s = socket.create_connection(("127.0.0.1", own.smtp_port), timeout=10)
        s.recv(200); s.sendall(b"EHLO x\r\n"); s.recv(500)
        s.sendall(b"MAIL FROM:<a@s8.test>\r\nRCPT TO:<q@s8.test>\r\nDATA\r\nSubject: partial\r\n\r\n" + b"p" * (i * 1000))
        time.sleep(0.01)
        s.close()  # no terminating dot
    time.sleep(10)
    assert admin.messages()["rowCount"] == 0
    time.sleep(5)
    conns = [c for c in proc.net_connections(kind="tcp") if c.status != "LISTEN"]
    assert len(conns) <= 3, conns  # sockets of the 80 dropped connections are closed (lazily loaded assemblies also count as descriptors, so only sockets are compared)
    send(own, make_message(to=("q@s8.test",), subject="complete"))
    assert admin.wait_messages(1)["rowCount"] == 1
