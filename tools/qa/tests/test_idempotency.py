"""Idempotency tests (stage 10, section 4): repeating an operation behaves as the contract of that operation says.

Each operation has an explicit contract in the table below (not one rule for everything):
  idempotent  - the second call leaves the same state; the status is 2xx
  once        - the second call is refused with 404/409 and changes nothing (no duplicate, no second side effect)
  accumulates - repeating is a new operation by design (SMTP delivery is at-least-once, so the same message sent twice
                is stored twice; that is not a defect and the duplicate must be intact)
"""
import time

import pytest

from harness import make_message, send

pytestmark = pytest.mark.layer("idempotency")


def one_message(srv, admin, subject):
    admin.delete_all_messages()
    send(srv, make_message(subject=subject))
    return admin.wait_messages(1)["results"][0]["id"]


@pytest.mark.covers("IDEM.mark_read", "POST /api/Messages/{id}/markRead")
def test_mark_read_is_idempotent(srv, admin):
    mid = one_message(srv, admin, "idem-read")
    r1, r2 = admin.post(f"/api/Messages/{mid}/markRead"), admin.post(f"/api/Messages/{mid}/markRead")
    assert (r1.status_code, r2.status_code) == (200, 200)
    assert admin.messages()["results"][0]["isUnread"] is False
    b1 = admin.post("/api/Messages/bulk/markRead", json={"ids": [mid]}).json()
    b2 = admin.post("/api/Messages/bulk/markRead", json={"ids": [mid]}).json()
    assert b1["updated"] == b2["updated"] == [mid] and not b1["notFound"] and not b2["notFound"]


@pytest.mark.covers("IDEM.delete_message", "DELETE /api/Messages/{id}", "POST /api/Messages/bulk/delete")
def test_delete_message_happens_once_then_reports_not_found(srv, admin):
    mid = one_message(srv, admin, "idem-del")
    assert admin.delete(f"/api/Messages/{mid}").status_code == 200
    assert admin.delete(f"/api/Messages/{mid}").status_code == 404
    b = admin.post("/api/Messages/bulk/delete", json={"ids": [mid]})
    assert b.status_code == 200 and b.json()["deleted"] == [] and b.json()["notFound"] == [mid]
    assert admin.messages()["rowCount"] == 0


@pytest.mark.covers("IDEM.create_user", "POST /api/admin/users", "DELETE /api/admin/users/{id}")
def test_create_user_once_delete_user_once(admin):
    name = "idem-user-" + str(int(time.time() * 1000) % 10**7)
    u = admin.create_user(name)
    r = admin.post("/api/admin/users", json={"userName": name, "role": "User", "password": "Tymczasowe-Haslo-Zielone-2026",
                                              "confirmPassword": "Tymczasowe-Haslo-Zielone-2026"})
    assert r.status_code == 409
    assert sum(1 for x in admin.get("/api/admin/users").json() if x["userName"] == name) == 1
    assert admin.delete(f"/api/admin/users/{u['id']}").status_code in (200, 204)
    assert admin.delete(f"/api/admin/users/{u['id']}").status_code == 404


@pytest.mark.covers("IDEM.folders", "POST /api/mail/folders", "DELETE /api/mail/folders/{id}")
def test_folder_create_once_delete_once(admin):
    name = "idem-folder-" + str(int(time.time() * 1000) % 10**7)
    f = admin.post("/api/mail/folders", json={"name": name})
    assert f.status_code == 200
    assert admin.post("/api/mail/folders", json={"name": name}).status_code == 409
    assert sum(1 for x in admin.get("/api/mail/folders").json() if x["name"] == name) == 1
    fid = f.json()["id"]
    assert admin.delete(f"/api/mail/folders/{fid}").status_code in (200, 204)
    assert admin.delete(f"/api/mail/folders/{fid}").status_code == 404


@pytest.mark.covers("IDEM.token_revoke", "DELETE /api/account/tokens/{tokenId}", "POST /api/account/tokens")
def test_token_revoke_once_and_revoked_token_stays_dead(srv, admin):
    r = admin.post("/api/account/tokens", json={"name": "idem", "expiresInDays": 1})
    assert r.status_code == 200
    value, tid = r.json()["value"], next(t["id"] for t in admin.get("/api/account/tokens").json() if t["name"] == "idem")
    from harness import Api
    assert Api.bearer(srv, value).get("/api/Messages").status_code == 200
    assert admin.delete(f"/api/account/tokens/{tid}").status_code in (200, 204)
    assert admin.delete(f"/api/account/tokens/{tid}").status_code in (204, 404)   # DELETE is idempotent: already gone
    assert Api.bearer(srv, value).get("/api/Messages").status_code == 401


@pytest.mark.covers("IDEM.settings_put", "PUT /api/admin/relay-rules", "PUT /api/admin/api-tokens/settings")
def test_replace_settings_with_the_same_value_twice_changes_nothing(admin):
    for path in ("/api/admin/relay-rules", "/api/admin/api-tokens/settings"):
        before = admin.get(path).json()
        body = before if path.endswith("relay-rules") else {k: v for k, v in before.items()}
        r1, r2 = admin.put(path, json=body), admin.put(path, json=body)
        assert r1.status_code < 300 and r2.status_code < 300, (path, r1.status_code, r1.text[:200], r2.status_code, r2.text[:200])
        assert admin.get(path).json() == before, path


@pytest.mark.covers("IDEM.smtp_at_least_once", "SMTP.reconnect")
def test_same_message_sent_twice_is_stored_twice_and_both_are_intact(srv, admin):
    """SMTP is at-least-once: a client that did not see the reply retries and the server cannot know. No deduplication
    by Message-ID is promised; two identical, complete copies must exist."""
    admin.delete_all_messages()
    m = make_message(subject="idem-twice", message_id="<fixed-id@qa.test>", text="same body")
    send(srv, m); send(srv, m)
    page = admin.wait_messages(2)
    assert page["rowCount"] == 2
    bodies = {admin.get(f"/api/Messages/{r['id']}/plaintext").text.strip() for r in page["results"]}
    assert bodies == {"same body"}


@pytest.mark.covers("IDEM.restart", "RECOVERY.restart")
def test_restart_is_idempotent_for_data_and_schema():
    from harness import Server
    s = Server().start()
    try:
        a = s.admin()
        send(s, make_message(subject="idem-restart"))
        a.wait_messages(1)
        for _ in range(3):
            s.restart()
            a = s.admin()
            assert a.messages()["rowCount"] == 1
    finally:
        s.cleanup()


# ---------------------------------------------------------------------------------------------------------------------
# Limits and refused repetitions (stage 11)
@pytest.mark.covers("IDEM.mark_read", "POST /api/Messages/bulk/markRead")
def test_mark_read_with_a_repeated_id_and_with_an_empty_list(srv, admin):
    mid = one_message(srv, admin, "idem-read-twice")
    r = admin.post("/api/Messages/bulk/markRead", json={"ids": [mid, mid, mid]})
    assert r.status_code == 200 and r.json() == {"updated": [mid], "notFound": []}, r.text
    assert admin.post("/api/Messages/bulk/markRead", json={"ids": []}).status_code == 400
    assert admin.messages()["results"][0]["isUnread"] is False


@pytest.mark.covers("IDEM.delete_message", "POST /api/Messages/bulk/delete")
def test_bulk_delete_with_a_repeated_id_and_with_an_empty_list(srv, admin):
    mid = one_message(srv, admin, "idem-delete-twice")
    assert admin.post("/api/Messages/bulk/delete", json={"ids": []}).status_code == 400
    assert admin.messages()["rowCount"] == 1, "an empty list must not mean everything"
    r = admin.post("/api/Messages/bulk/delete", json={"ids": [mid, mid]})
    assert r.status_code == 200 and r.json() == {"deleted": [mid], "notFound": []}, r.text


@pytest.mark.covers("IDEM.token_revoke", "DELETE /api/account/tokens/{tokenId}")
def test_parallel_revocation_of_one_token_has_no_error_and_leaves_the_others(srv, admin):
    from concurrent.futures import ThreadPoolExecutor
    from harness import Api
    keep, gone = admin.create_token("idem-keep"), admin.create_token("idem-gone")
    tid = next(t["id"] for t in admin.get("/api/account/tokens").json() if t["name"] == "idem-gone")
    with ThreadPoolExecutor(8) as ex:
        codes = list(ex.map(lambda _: admin.delete(f"/api/account/tokens/{tid}").status_code, range(8)))
    assert set(codes) <= {200, 204, 404} and set(codes) & {200, 204}, codes
    assert Api.bearer(srv, gone).get("/api/Messages").status_code == 401
    assert Api.bearer(srv, keep).get("/api/Messages").status_code == 200


@pytest.mark.covers("IDEM.settings_put", "PUT /api/admin/relay-rules", "PUT /api/admin/api-tokens/settings", "POST /api/Server")
def test_refused_settings_change_nothing_however_often_they_are_sent(admin):
    invalid = {"/api/admin/relay-rules": {"rules": [{"name": "", "action": "NOPE"}]},
               "/api/admin/api-tokens/settings": {"tokenLength": -1, "defaultExpiryDays": 0, "maxExpiryDays": -1}}
    for path, body in invalid.items():
        before = admin.get(path).json()
        assert [admin.put(path, json=body).status_code for _ in range(2)] == [400, 400], path
        assert admin.get(path).json() == before, path
    before = admin.get("/api/Server").json()
    assert [admin.post("/api/Server", json={"tlsMode": "Bogus", "numberOfMessagesToKeep": 9}).status_code for _ in range(2)] == [400, 400]
    assert admin.get("/api/Server").json() == before


@pytest.mark.covers("IDEM.restart", "RECOVERY.restart")
def test_what_was_deleted_revoked_or_refused_stays_so_after_restarts():
    """Also the smallest case: the last restart happens with an empty mailbox."""
    from harness import Api, Server
    s = Server().start()
    try:
        a = s.admin()
        token = a.create_token("restart")
        tid = next(t["id"] for t in a.get("/api/account/tokens").json() if t["name"] == "restart")
        user = a.create_user("restart-gone")
        send(s, make_message(subject="restart-gone"))
        mid = a.wait_messages(1)["results"][0]["id"]
        assert a.delete(f"/api/Messages/{mid}").status_code == 200
        assert a.delete(f"/api/account/tokens/{tid}").status_code in (200, 204)
        assert a.delete(f"/api/admin/users/{user['id']}").status_code in (200, 204)
        for _ in range(2):
            s.restart()
            a = s.admin()
            assert a.messages()["rowCount"] == 0
            assert a.get(f"/api/Messages/{mid}").status_code == 404
            assert Api.bearer(s, token).get("/api/Messages").status_code == 401
            assert not [u for u in a.get("/api/admin/users").json() if u["userName"] == "restart-gone"]
            with pytest.raises(AssertionError, match="login restart-gone: 40"):
                Api.login(s, "restart-gone", "Tymczasowe-Haslo-Zielone-2026")
    finally:
        s.cleanup()
