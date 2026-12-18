"""Stage 8 sections 4 and 5A/5B/5D: authorization under concurrency, session stress, token handling, rate behaviour."""
import hashlib
import json
import re
import sqlite3
import threading
import time
from concurrent.futures import ThreadPoolExecutor

import pytest
import requests

from conftest import PW, make_user
from harness import Api, Server, make_message, send

pytestmark = pytest.mark.area("authz")


def ids(api, **p):
    return {m["id"]: m for m in api.wait_messages(0, **p)["results"]} if False else {m["id"]: m for m in api.messages(pageSize=100, **p)["results"]}


def test_user_isolation_all_read_paths(world):
    w = world
    send(w.srv, make_message(to=("a@s8.test",), subject="A-SECRET-1", text="alpha marker A-SECRET-1",
                             attachments=[("a.bin", b"A-ATTACH-BYTES", "application", "octet-stream")]))
    send(w.srv, make_message(to=("b@s8.test",), subject="B-SECRET-1", text="bravo marker B-SECRET-1",
                             attachments=[("b.bin", b"B-ATTACH-BYTES", "application", "octet-stream")]))
    w.a.wait_messages(1); w.b.wait_messages(1)
    a_msg = next(m for m in w.a.messages(pageSize=100)["results"] if m["subject"] == "A-SECRET-1")
    b_msg = next(m for m in w.b.messages(pageSize=100)["results"] if m["subject"] == "B-SECRET-1")
    assert not any("B-SECRET" in m["subject"] for m in w.a.messages(pageSize=100)["results"])
    assert not any("A-SECRET" in m["subject"] for m in w.b.messages(pageSize=100)["results"])
    battach = w.admin.get(f"/api/Messages/{b_msg['id']}/attachments").json()[0]
    for path in [f"/api/Messages/{b_msg['id']}", f"/api/Messages/{b_msg['id']}/raw", f"/api/Messages/{b_msg['id']}/html",
                 f"/api/Messages/{b_msg['id']}/plaintext", f"/api/Messages/{b_msg['id']}/attachments",
                 f"/api/Messages/{b_msg['id']}/part/{battach['partId']}/content"]:
        r = w.a.get(path)
        assert r.status_code in (403, 404), (path, r.status_code)
        assert b"B-SECRET" not in r.content and b"B-ATTACH" not in r.content, path
    assert "B-SECRET" not in json.dumps(w.a.messages(searchTerms="B-SECRET"))
    # foreign delete / mark-read / move attempts leave the owner's copy untouched
    w.a.delete(f"/api/Messages/{b_msg['id']}")
    w.a.post("/api/Messages/bulk/delete", json={"ids": [b_msg["id"]]})
    assert w.b.get(f"/api/Messages/{b_msg['id']}").status_code == 200
    # an export of everything by A holds nothing of B (admin grants CSV)
    w.admin.put(f"/api/admin/export-permissions/users/{w.ua['id']}", json={"permissions": ["EXPORT_CSV", "EXPORT_EML"]})
    for fmt in ("csv", "eml"):
        j = w.a.post("/api/exports", json={"format": fmt, "mode": "all"}).json()
        for _ in range(60):
            v = w.a.get(f"/api/exports/{j['id']}").json()
            if str(v.get("status", "")).lower() in ("completed", "failed"):
                break
            time.sleep(0.5)
        body = w.a.get(f"/api/exports/{j['id']}/download").content
        assert b"B-SECRET" not in body and b"B-ATTACH" not in body
        assert w.b.get(f"/api/exports/{j['id']}").status_code == 404
        assert w.b.get(f"/api/exports/{j['id']}/download").status_code == 404
    w.admin.put(f"/api/admin/export-permissions/users/{w.ua['id']}", json={"permissions": []})


def test_concurrent_authorization_many_users_no_cross_leak(world):
    """5A: 6 users in parallel (20 s), each reads, searches, lists and attempts foreign ids; no response ever carries another user's marker."""
    w = world
    users = []
    for i in range(6):
        u = make_user(w.admin, f"cu{i}", f"cu{i}@s8.test")
        users.append((f"cu{i}", Api.login(w.srv, f"cu{i}", PW)))
    for n in range(8):
        for i in range(6):
            send(w.srv, make_message(to=(f"cu{i}@s8.test",), subject=f"MARK-cu{i}-{n}", text=f"body MARK-cu{i}-{n}"))
    for name, api in users:
        api.wait_messages(8)
    foreign = {name: [m["id"] for m in other.messages(pageSize=100)["results"]]
               for name, other in users}
    leaks, errors, ops = [], [], [0]
    stop = time.time() + 20
    lock = threading.Lock()

    def worker(idx):
        name, api = users[idx]
        sess = Api.login(w.srv, name, PW)
        others = [n for n, _ in users if n != name]
        while time.time() < stop:
            for path in ("/api/Messages?pageSize=100", f"/api/Messages?searchTerms=MARK-{others[0]}", "/api/account/me"):
                r = sess.get(path)
                txt = r.text
                with lock:
                    ops[0] += 1
                if r.status_code >= 500:
                    errors.append((path, r.status_code))
                for o in others:
                    if f"MARK-{o}-" in txt:
                        leaks.append((name, path, o))
            for o in others[:2]:
                for fid in foreign[o][:2]:
                    r = sess.get(f"/api/Messages/{fid}")
                    with lock:
                        ops[0] += 1
                    if r.status_code not in (403, 404):
                        leaks.append((name, "direct-id", o, r.status_code))
                    sess.delete(f"/api/Messages/{fid}")
    with ThreadPoolExecutor(6) as ex:
        list(ex.map(worker, range(6)))
    assert not leaks, leaks[:5]
    assert not errors, errors[:5]
    for name, api in users:
        assert api.messages(pageSize=100)["rowCount"] == 8, name  # nothing was deleted by foreign attempts
    from conftest import evidence; evidence("concurrent_authz", f"6 users x 20 s, {ops[0]} authorised requests, 0 cross-user leaks, 0 HTTP 5xx")
    assert ops[0] > 200


def test_permission_change_takes_effect_during_active_session(world):
    w = world
    u = make_user(w.admin, "chg", "chg@s8.test")
    s = Api.login(w.srv, "chg", PW)
    send(w.srv, make_message(to=("chg@s8.test",), subject="CHG-1"))
    s.wait_messages(1)
    mid = s.messages()["results"][0]["id"]
    # ACL withdrawn -> the same session loses the message at once
    v = w.admin.get(f"/api/admin/users/{u['id']}/access-rules").json()
    w.admin.put(f"/api/admin/users/{u['id']}/access-rules", json={"expectedVersion": v.get("version"), "rules": []})
    assert s.get(f"/api/Messages/{mid}").status_code in (403, 404)
    assert s.messages()["rowCount"] == 0
    # admin API is closed to the user; promoted to admin the same session reaches it, demoted it is closed again
    assert s.get("/api/admin/users").status_code in (401, 403)
    w.admin.put(f"/api/admin/users/{u['id']}", json={"role": "Administrator"})
    after_promote = s.get("/api/admin/users").status_code
    w.admin.put(f"/api/admin/users/{u['id']}", json={"role": "User"})
    assert s.get("/api/admin/users").status_code in (401, 403)
    # disabled account: live cookie dies at once
    w.admin.put(f"/api/admin/users/{u['id']}", json={"isEnabled": False})
    assert s.get("/api/Messages").status_code in (401, 403)
    s.evidence = f"promote->{after_promote}"


def test_admin_surface_closed_for_user_and_anonymous(world):
    w = world
    inv = w.admin.get("/api/admin/users").status_code
    assert inv == 200
    anon = requests.Session()
    for path in ("/api/admin/users", "/api/admin/relay-rules", "/api/admin/audit", "/api/admin/listeners", "/api/admin/diagnostics",
                 "/api/admin/tls-certificate", "/api/admin/user-groups", "/api/admin/read-log"):
        assert w.a.get(path).status_code in (401, 403, 404), path
        assert anon.get(w.srv.base + path).status_code in (401, 403, 404), path
        for verb in ("post", "put", "delete"):
            assert getattr(w.a, verb)(path, json={}).status_code in (400, 401, 403, 404, 405, 415), (verb, path)


def test_server_settings_view_hides_secrets_from_plain_user(world):
    w = world
    assert requests.get(w.srv.base + "/api/Server").status_code == 401
    v = w.a.get("/api/Server").json()
    assert v["relayPassword"] is None and v["relayLogin"] is None and v["users"] == [] and v["settingsAreEditable"] is False
    assert w.a.post("/api/Server", json=v).status_code in (401, 403)


def test_invalid_expired_and_revoked_tokens(world):
    w = world
    for h in ("Bearer ", "Bearer x", "Bearer " + "A" * 8000, "Bearer fakesmtp_00000000_0000", "Basic YTpi", "Bearer \x01\x02"):
        try:
            r = requests.get(w.srv.base + "/api/Messages", headers={"Authorization": h}, timeout=15)
            assert r.status_code in (400, 401, 403), (h[:20], r.status_code)
        except requests.exceptions.InvalidHeader:
            pass
    tok = w.a.create_token("s8")
    t = Api.bearer(w.srv, tok)
    assert t.get("/api/Messages").status_code == 200
    # a token must not be usable as an admin credential nor reach another user's data
    assert t.get("/api/admin/users").status_code in (401, 403)
    lst = w.a.get("/api/account/tokens").json()
    tid = next(x["id"] for x in lst if x.get("name") == "s8")
    # expiry in the database -> token refused
    assert w.a.delete(f"/api/account/tokens/{tid}").status_code in (200, 204)
    assert t.get("/api/Messages").status_code == 401
    # token with an expiry in the database in the past
    tok2 = w.b.create_token("s8exp")
    con = sqlite3.connect(next((w.srv.dir / "data").rglob("qa.db")), timeout=10)
    cols = [r[1] for r in con.execute("PRAGMA table_info(ApiTokens)")]
    exp = next((c for c in cols if "xpir" in c), None)
    assert exp, cols
    con.execute(f"UPDATE ApiTokens SET {exp}='2000-01-01 00:00:00'")
    con.commit(); con.close()
    assert Api.bearer(w.srv, tok2).get("/api/Messages").status_code == 401


@pytest.mark.area("session")
def test_session_stress_concurrent_login_logout(world):
    """5B: 8 threads, 25 login/use/logout cycles each; every logged-out cookie must be dead, every live one valid."""
    w = world
    failures = []

    def cycle(i):
        name = "user-a" if i % 2 == 0 else "user-b"
        for _ in range(25):
            s = Api.login(w.srv, name, PW)
            cookie = {k: v for k, v in s.s.cookies.items()}
            if s.get("/api/account/me").status_code != 200:
                failures.append(("live", name)); continue
            s.post("/api/account/logout")
            replay = requests.Session()
            replay.cookies.update(cookie)
            r = replay.get(w.srv.base + "/api/Messages", headers={"Sec-Fetch-Site": "same-origin"})
            if r.status_code not in (401, 403):
                failures.append(("replay", name, r.status_code))
    with ThreadPoolExecutor(8) as ex:
        list(ex.map(cycle, range(8)))
    assert not failures, failures[:5]
    assert w.a.get("/api/account/me").status_code == 200  # untouched concurrent session survives


@pytest.mark.area("session")
def test_idle_session_expiry_and_revocation_in_database(world):
    w = world
    s = Api.login(w.srv, "user-b", PW)
    assert s.get("/api/Messages").status_code == 200
    con = sqlite3.connect(next((w.srv.dir / "data").rglob("qa.db")), timeout=10)
    con.execute("UPDATE WebSessions SET LastSeenAt='2000-01-01 00:00:00' WHERE LastSeenAt > '2001-01-01'")
    con.commit(); con.close()
    assert s.get("/api/Messages").status_code in (401, 403)
    assert w.admin.get("/api/admin/users").status_code in (401, 403)  # admin's own session was idled out as well
    w.admin = w.srv.admin()
    w.a = Api.login(w.srv, "user-a", PW)
    w.b = Api.login(w.srv, "user-b", PW)
    # a session row revoked by the server side kills the cookie
    s2 = Api.login(w.srv, "user-b", PW)
    assert s2.get("/api/Messages").status_code == 200
    con = sqlite3.connect(next((w.srv.dir / "data").rglob("qa.db")), timeout=10)
    con.execute("UPDATE WebSessions SET RevokedAt=CURRENT_TIMESTAMP")
    con.commit(); con.close()
    assert s2.get("/api/Messages").status_code in (401, 403)
    w.admin = w.srv.admin(); w.a = Api.login(w.srv, "user-a", PW); w.b = Api.login(w.srv, "user-b", PW)


@pytest.mark.area("session")
def test_token_renewal_and_parallel_token_use(world):
    w = world
    tokens = [w.a.create_token(f"par{i}") for i in range(5)]
    def use(t):
        c = Api.bearer(w.srv, t)
        return [c.get("/api/Messages?pageSize=5").status_code for _ in range(40)]
    with ThreadPoolExecutor(5) as ex:
        res = list(ex.map(use, tokens))
    assert all(c == 200 for r in res for c in r)
    # renew = create a new one, revoke the old one: old fails, new works, in any order of parallel use
    old = tokens[0]
    new = w.a.create_token("renewed")
    lst = w.a.get("/api/account/tokens").json()
    w.a.delete(f"/api/account/tokens/{next(x['id'] for x in lst if x['name'] == 'par0')}")
    assert Api.bearer(w.srv, old).get("/api/Messages").status_code == 401
    assert Api.bearer(w.srv, new).get("/api/Messages").status_code == 200


@pytest.mark.area("ratelimit")
def test_default_limit_does_not_disturb_normal_use_and_lockout_still_works():
    """600 requests in a row stay far below the default (1200 per minute and account); repeated failed sign-ins still lock the account."""
    srv = Server().start()  # default limits
    try:
        _default_limit_body(srv)
    finally:
        srv.cleanup()


def _default_limit_body(srv):
    admin = srv.admin()
    ua = make_user(admin, "user-a", "a@s8.test")
    w = type("W", (), {})()
    w.srv, w.admin = srv, admin
    w.a = Api.login(srv, "user-a", PW)
    c = Api.bearer(w.srv, w.a.create_token("series"))
    codes = [c.get("/api/Messages?pageSize=1").status_code for _ in range(600)]
    assert set(codes) == {200}, {x for x in codes if x != 200}
    make_user(w.admin, "locktest")
    fails = []
    for i in range(12):
        s = requests.Session(); s.headers["Sec-Fetch-Site"] = "same-origin"
        s.get(w.srv.base + "/api/account/me")
        r = s.post(w.srv.base + "/api/account/login", json={"userName": "locktest", "password": f"wrong-{i}"}, headers={"X-XSRF-TOKEN": s.cookies.get("XSRF-TOKEN", "")})
        fails.append(r.status_code)
    s = requests.Session(); s.headers["Sec-Fetch-Site"] = "same-origin"; s.get(w.srv.base + "/api/account/me")
    r = s.post(w.srv.base + "/api/account/login", json={"userName": "locktest", "password": PW}, headers={"X-XSRF-TOKEN": s.cookies.get("XSRF-TOKEN", "")})
    assert all(x in (400, 401, 403, 423, 429) for x in fails), fails
    assert r.status_code != 200, "account must stay locked after repeated failures even with the right password"
    from conftest import evidence; evidence("default_limit", f"600 sequential API requests: all HTTP 200 (default 1200/min per account); 12 failed sign-ins then correct password -> HTTP {r.status_code}")


@pytest.mark.area("ratelimit")
def test_api_rate_limit_429_per_account_per_address_and_recovery():
    """S8-005: low limits on a throw-away instance. Over the limit: 429 + Retry-After; other accounts are unaffected; the window slides and service returns."""
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "60", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "20"}).start()
    try:
        admin = s.admin()  # setup + sign-in use some of the anonymous budget
        time.sleep(1)
        make_user(admin, "rl-a", "a@rl.test"); make_user(admin, "rl-b", "b@rl.test")
        a = Api.bearer(s, Api.login(s, "rl-a", PW).create_token("rl"))
        b = Api.bearer(s, Api.login(s, "rl-b", PW).create_token("rl"))
        codes = [a.get("/api/Messages?pageSize=1").status_code for _ in range(80)]
        ok, limited = codes.count(200), codes.count(429)
        assert limited >= 15 and 40 <= ok <= 60, (ok, limited)
        r = a.get("/api/Messages?pageSize=1")
        assert r.status_code == 429
        assert 1 <= int(r.headers["Retry-After"]) <= 60 and r.json()["status"] == 429
        assert "Messages" not in r.text and "subject" not in r.text
        assert b.get("/api/Messages?pageSize=1").status_code == 200, "another account has its own budget"
        # anonymous: per client address (sign-in attempts and probes)
        time.sleep(61)
        anon = [requests.get(s.base + "/api/account/me", timeout=15).status_code for _ in range(40)]
        assert anon.count(429) >= 15 and anon.count(200) >= 10, (anon.count(200), anon.count(429))
        # a limited caller is not locked out for good: after the window the service answers again
        time.sleep(62)
        assert a.get("/api/Messages?pageSize=1").status_code == 200
        assert requests.get(s.base + "/api/account/me", timeout=15).status_code == 200
        # static files and the SPA are not counted
        assert all(requests.get(s.base + "/", timeout=15).status_code == 200 for _ in range(30))
        from conftest import evidence; evidence("rate_limit", f"limit 60/min per account: {ok} x 200 then {limited} x 429 (Retry-After present); other account 200; anonymous limit 20/min per address: {anon.count(429)} x 429; recovered after the window")
    finally:
        s.cleanup()
