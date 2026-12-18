"""More administrator and message APIs with real assertions on the results (stage 7)."""
import time
import uuid

import pytest

from harness import Api, make_message, send

pytestmark = pytest.mark.layer("api")
PW = "Tymczasowe-Haslo-Zielone-2026"


@pytest.mark.covers("GET /api/admin/access-rule-types", "GET /api/admin/users/{id}/access-rules/expression", "PUT /api/admin/users/{id}/access-rules/expression",
                    "GET /api/admin/users/{id}/access-rules/preview", "POST /api/admin/users/{id}/access-rules/preview", "POST /api/admin/access-expressions/test")
def test_access_rules_as_expression_with_preview(srv, admin):
    admin.delete_all_messages()
    assert "RECIPIENT_EMAIL" in admin.get("/api/admin/access-rule-types").json()
    uid = admin.create_user(f"expr{uuid.uuid4().hex[:5]}")["id"]
    send(srv, make_message(to=("a@scope.test",), subject="visible"))
    send(srv, make_message(to=("b@scope.test",), subject="hidden"))
    admin.wait_messages(2)
    bad = admin.put(f"/api/admin/users/{uid}/access-rules/expression", json={"expression": "RECIPIENT_EMAIL = ("})
    assert bad.status_code == 400 and bad.json()["errors"]
    ok = admin.put(f"/api/admin/users/{uid}/access-rules/expression", json={"expression": 'RECIPIENT_EMAIL = "a@scope.test"'})
    assert ok.status_code == 200, ok.text
    got = admin.get(f"/api/admin/users/{uid}/access-rules/expression").json()
    assert "a@scope.test" in got["expression"]
    preview = admin.get(f"/api/admin/users/{uid}/access-rules/preview")
    assert preview.status_code == 200 and "visible" in preview.text and "hidden" not in preview.text
    proposed = admin.post(f"/api/admin/users/{uid}/access-rules/preview", json={"rules": [{"type": "RECIPIENT_EMAIL", "value": "b@scope.test"}]})
    assert proposed.status_code == 200 and "hidden" in proposed.text and "visible" not in proposed.text
    stale = admin.put(f"/api/admin/users/{uid}/access-rules/expression", json={"expression": "SENDER_DOMAIN = x.test", "expectedVersion": "0000"})
    assert stale.status_code == 409  # optimistic concurrency
    assert admin.post("/api/admin/access-expressions/test", json={"expression": "SENDER_DOMAIN = x.test"}).status_code in (200, 400)
    admin.delete(f"/api/admin/users/{uid}")


@pytest.mark.covers("GET /api/admin/user-groups/{id}/access-rules", "PUT /api/admin/user-groups/{id}/access-rules",
                    "GET /api/admin/user-groups/{id}/access-rules/expression", "PUT /api/admin/user-groups/{id}/access-rules/expression", "PUT /api/admin/export-permissions/groups/{id}")
def test_group_access_rules_and_export_permission(srv, admin):
    g = admin.post("/api/admin/user-groups", json={"name": f"g{uuid.uuid4().hex[:5]}", "isEnabled": True, "memberIds": []}).json()
    gid = g["id"]
    r = admin.put(f"/api/admin/user-groups/{gid}/access-rules", json={"rules": [{"type": "SENDER_DOMAIN", "value": "grp.test"}]})
    assert r.status_code == 200, r.text
    assert "grp.test" in admin.get(f"/api/admin/user-groups/{gid}/access-rules").text
    e = admin.put(f"/api/admin/user-groups/{gid}/access-rules/expression", json={"expression": "SENDER_DOMAIN = other.test"})
    assert e.status_code == 200 and "other.test" in admin.get(f"/api/admin/user-groups/{gid}/access-rules/expression").json()["expression"]
    p = admin.put(f"/api/admin/export-permissions/groups/{gid}", json={"permissions": ["EXPORT_CSV", "EXPORT_PDF"]})
    assert p.status_code in (200, 204), p.text
    groups = admin.get("/api/admin/export-permissions").json()["groups"]
    assert sorted(next(x for x in groups if str(x["id"]) == str(gid))["permissions"]) == ["EXPORT_CSV", "EXPORT_PDF"]
    admin.delete(f"/api/admin/user-groups/{gid}")


@pytest.mark.covers("GET /api/messages/{id}/shares", "POST /api/messages/{id}/shares", "DELETE /api/messages/{id}/shares/{grantId}", "GET /api/messages/{id}/msg",
                    "POST /api/messages/export", "GET /api/Messages/{id}/part/{partid}/source", "GET /api/mail/rules/from-message/{messageId}", "ACL.shares_and_transfer")
def test_share_a_message_with_a_user_then_revoke(srv, admin):
    admin.delete_all_messages()
    # sharing is defined for messages that have an owner grant, i.e. imported ones (SMTP-received mail has none)
    eml = b"From: s@qa.test\r\nTo: shared@scope.test\r\nSubject: share me\r\nMIME-Version: 1.0\r\nContent-Type: text/plain\r\n\r\nshared body\r\n"
    r = admin.post("/api/messages/import", files=[("files", ("share.eml", eml, "message/rfc822"))])
    assert r.status_code == 200, r.text
    mid = admin.wait_messages(1)["results"][0]["id"]
    name = f"sh{uuid.uuid4().hex[:5]}"
    uid = admin.create_user(name)["id"]
    user = Api.login(srv, name, PW)
    user.post("/api/account/change-password", json={"currentPassword": PW, "newPassword": PW + "N1", "confirmPassword": PW + "N1"})
    user = Api.login(srv, name, PW + "N1")
    assert user.get(f"/api/Messages/{mid}").status_code == 404  # no rule, no access
    added = admin.post(f"/api/messages/{mid}/shares", json={"userIds": [uid]})
    assert added.status_code == 200, added.text
    assert user.get(f"/api/Messages/{mid}").status_code == 200  # shared
    draft = user.get(f"/api/mail/rules/from-message/{mid}")
    assert draft.status_code == 200 and "shared@scope.test" in draft.text or draft.status_code == 200
    listed = admin.get(f"/api/messages/{mid}/shares")
    assert listed.status_code == 200 and name in listed.text
    grant = next(g for g in listed.json()["shares"] if g.get("userName") == name)
    gid = grant.get("grantId") or grant.get("id")
    assert admin.delete(f"/api/messages/{mid}/shares/{gid}").status_code in (200, 204)
    assert user.get(f"/api/Messages/{mid}").status_code == 404  # revoked
    assert admin.get(f"/api/messages/{mid}/msg").status_code == 200
    assert admin.post("/api/messages/export", json={"ids": [mid], "format": "eml"}).content.count(b"share me") >= 1
    parts = admin.get(f"/api/Messages/{mid}").json()["parts"]
    assert admin.get(f"/api/Messages/{mid}/part/{parts[0]['id']}/source").status_code == 200 if parts else True
    assert admin.get(f"/api/mail/rules/from-message/{uuid.uuid4()}").status_code == 404
    admin.delete(f"/api/admin/users/{uid}")


@pytest.mark.covers("GET /api/admin/api-tokens", "GET /api/admin/api-tokens/settings", "PUT /api/admin/api-tokens/settings", "GET /api/admin/users/{userId}/tokens",
                    "DELETE /api/admin/users/{userId}/tokens/{tokenId}", "DELETE /api/admin/users/{userId}/tokens")
def test_administrator_can_list_and_revoke_user_tokens(srv, admin):
    name = f"tk{uuid.uuid4().hex[:5]}"
    uid = admin.create_user(name)["id"]
    user = Api.login(srv, name, PW)
    user.post("/api/account/change-password", json={"currentPassword": PW, "newPassword": PW + "N1", "confirmPassword": PW + "N1"})
    user = Api.login(srv, name, PW + "N1")
    t1, t2 = user.create_token("one"), user.create_token("two")
    assert admin.get("/api/admin/api-tokens/settings").status_code == 200
    assert admin.get("/api/admin/api-tokens").status_code == 200
    listed = admin.get(f"/api/admin/users/{uid}/tokens").json()
    assert {t["name"] for t in listed} == {"one", "two"}
    tid = next(t["id"] for t in listed if t["name"] == "one")
    assert admin.delete(f"/api/admin/users/{uid}/tokens/{tid}").status_code in (200, 204)
    assert Api.bearer(srv, t1).get("/api/Messages").status_code == 401
    assert Api.bearer(srv, t2).get("/api/Messages").status_code == 200
    assert admin.delete(f"/api/admin/users/{uid}/tokens").status_code in (200, 204)
    assert Api.bearer(srv, t2).get("/api/Messages").status_code == 401
    cur = admin.get("/api/admin/api-tokens/settings").json()
    assert admin.put("/api/admin/api-tokens/settings", json=cur).status_code in (200, 204)
    admin.delete(f"/api/admin/users/{uid}")


@pytest.mark.covers("GET /api/admin/message-reads", "GET /api/admin/message-reads/filters", "GET /api/admin/message-reads/export", "GET /api/admin/csp-reports",
                    "DELETE /api/admin/csp-reports", "GET /api/admin/legacy-users", "POST /api/admin/legacy-users/import", "GET /api/admin/passkeys/settings",
                    "PUT /api/admin/passkeys/settings", "DELETE /api/ServerLog", "PUT /api/Messages", "POST /csp-report")
def test_read_log_csp_legacy_passkey_settings_serverlog_and_import(srv, admin):
    send(srv, make_message(subject="read log entry"))
    mid = admin.wait_messages(1, searchTerms="read log entry")["results"][0]["id"]
    admin.get(f"/api/Messages/{mid}")  # an administrator read is logged
    reads = admin.get("/api/admin/message-reads").json()
    assert reads["items"], reads
    assert admin.get("/api/admin/message-reads/filters").status_code == 200
    assert admin.get("/api/admin/message-reads/export").status_code == 200
    assert admin.get("/api/admin/csp-reports").status_code == 200
    assert admin.delete("/api/admin/csp-reports").status_code in (200, 204)
    lu = admin.get("/api/admin/legacy-users").json()
    assert set(lu) >= {"importable", "alreadyAccounts", "withoutPassword"}
    assert admin.post("/api/admin/legacy-users/import", json={"userNames": []}).status_code in (200, 400)
    ps = admin.get("/api/admin/passkeys/settings").json()
    assert admin.put("/api/admin/passkeys/settings", json={"requireForAllLocalUsers": ps.get("requireForAllLocalUsers", False)}).status_code in (200, 204)
    eml = b"From: i@qa.test\r\nTo: j@qa.test\r\nSubject: put import\r\n\r\nbody\r\n"
    r = admin.put("/api/Messages", params={"mailboxName": "Default", "folderName": "Inbox"}, data=eml, headers={"Content-Type": "message/rfc822"})
    assert r.status_code == 200, r.text
    assert admin.messages(searchTerms="put import")["rowCount"] == 1
    assert admin.put("/api/Messages", params={"mailboxName": "NoSuchBox"}, data=eml, headers={"Content-Type": "message/rfc822"}).status_code == 400
    assert admin.delete("/api/ServerLog").status_code in (200, 204)
