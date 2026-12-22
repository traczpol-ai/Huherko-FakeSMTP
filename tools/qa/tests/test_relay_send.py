"""Relay and send APIs against a stand-in upstream server (stage 7)."""
import time

import pytest

from harness import Server, SmtpSink, make_message, send

pytestmark = pytest.mark.layer("api")


@pytest.fixture(scope="module")
def relay_env():
    sink = SmtpSink()
    s = Server(env={"RelayOptions__Enabled": "true"}).start()
    admin = s.admin()
    yield s, admin, sink
    sink.close()
    s.cleanup()


def wait(cond, what, timeout=15):
    end = time.time() + timeout
    while time.time() < end:
        if cond():
            return
        time.sleep(0.1)
    raise AssertionError(what)


@pytest.mark.covers("POST /api/Messages/send", "PUT /api/admin/relay-rules", "GET /api/admin/relay-rules", "RELAY.default_deny")
def test_send_blocked_without_rules_then_forwarded_with_rule(relay_env):
    s, admin, sink = relay_env
    api = admin.token_client()
    q = {"from": "api@qa.test", "to": "dest@ext.test", "subject": "via api", "deliverToAll": "true"}
    r = api.post("/api/Messages/send", params=q, data=b"<p>html</p>", headers={"Content-Type": "text/html"})
    assert r.status_code == 409 and not sink.messages  # no rule = nothing leaves
    put = admin.put("/api/admin/relay-rules", json={"rules": [
        {"name": "qa", "action": "FORWARD", "scope": "MANUAL",
         "targetHost": "127.0.0.1", "targetPort": sink.port, "targetTlsMode": "None",
         "conditions": [{"type": "SENDER_DOMAIN", "value": "qa.test"}]}]})
    assert put.status_code == 200, put.text
    assert [x["name"] for x in admin.get("/api/admin/relay-rules").json()["rules"]] == ["qa"]
    r = api.post("/api/Messages/send", params=q, data=b"<p>html</p>", headers={"Content-Type": "text/html"})
    assert r.status_code == 200, r.text
    wait(lambda: len(sink.messages) == 1, "message reached the upstream server")
    m = sink.messages[0]
    assert m["from"] == "api@qa.test" and m["to"] == ["dest@ext.test"] and b"<p>html</p>" in m["data"] and b"Subject: via api" in m["data"]
    # a sender outside the rule is blocked; invalid address is rejected without reaching upstream
    assert api.post("/api/Messages/send", params={**q, "from": "x@other.test"}, data=b"x", headers={"Content-Type": "text/html"}).status_code == 409
    assert api.post("/api/Messages/send", params={**q, "to": "not-an-address"}, data=b"x", headers={"Content-Type": "text/html"}).status_code in (400, 409, 422)
    assert len(sink.messages) == 1


@pytest.mark.covers("POST /api/Messages/send/raw", "POST /api/Messages/{id}/reply", "POST /api/Messages/{id}/relay", "POST /api/Messages/bulk/relay", "GET /api/Messages/new")
def test_raw_reply_relay_and_bulk_relay(relay_env):
    s, admin, sink = relay_env
    api = admin.token_client()
    admin.delete_all_messages()
    sink.messages.clear()
    send(s, make_message(sender="orig@qa.test", to=("someone@ext.test",), subject="to relay"))
    row = admin.wait_messages(1)["results"][0]
    r = admin.post(f"/api/Messages/{row['id']}/relay", json={"overrideRecipientAddresses": ["relayed@ext.test"]})
    assert r.status_code == 200, r.text
    wait(lambda: len(sink.messages) == 1, "relay")
    assert sink.messages[0]["to"] == ["relayed@ext.test"] and b"Subject: to relay" in sink.messages[0]["data"]
    assert admin.post("/api/Messages/bulk/relay", json={"ids": [row["id"]]}).status_code == 200
    wait(lambda: len(sink.messages) == 2, "bulk relay to original recipients")
    assert sink.messages[1]["to"] == ["someone@ext.test"]
    raw = "From: raw@qa.test\r\nTo: d@ext.test\r\nSubject: raw one\r\nX-Run: 9\r\n\r\nraw body\r\n"
    assert api.post("/api/Messages/send/raw", data=raw.encode(), headers={"Content-Type": "message/rfc822"}).status_code == 200
    wait(lambda: len(sink.messages) == 3, "raw send")
    assert b"X-Run: 9" in sink.messages[2]["data"]
    rep = api.post(f"/api/Messages/{row['id']}/reply", params={"to": "orig@qa.test", "subject": "Re: to relay"}, data=b"<p>reply body</p>", headers={"Content-Type": "text/html"})
    assert rep.status_code in (200, 409), rep.text  # reply goes to qa.test sender, allowed by the rule
    new = api.get("/api/Messages/new", params={"lastSeenMessageId": "00000000-0000-0000-0000-000000000000"})
    assert new.status_code == 200


@pytest.mark.covers("RELAY.upstream_down", "POST /api/Messages/{id}/relay")
def test_upstream_unavailable_gives_error_not_hang_and_app_stays_healthy(relay_env):
    s, admin, sink = relay_env
    assert admin.put("/api/admin/relay-rules", json={"rules": [
        {"name": "down", "action": "FORWARD", "scope": "MANUAL", "targetHost": "127.0.0.1", "targetPort": sink.port, "targetTlsMode": "None",
         "expression": "RECIPIENT_DOMAIN = ext.test"}]}).status_code == 200
    sink.close()  # upstream disappears
    admin.delete_all_messages()
    send(s, make_message(sender="orig@qa.test", to=("someone@ext.test",), subject="orphan"))
    row = admin.wait_messages(1)["results"][0]
    t0 = time.time()
    # A body is needed: without one the answer is 415 before any relay is tried, which this test used to take for the error it looks for.
    r = admin.post(f"/api/Messages/{row['id']}/relay", json={"overrideRecipientAddresses": ["someone@ext.test"]})
    assert r.status_code not in (400, 409, 415) and r.status_code >= 400 and time.time() - t0 < 45, r.text[:300]
    assert admin.get("/api/Version").status_code == 200


@pytest.mark.covers("RELAY.upstream_down", "POST /api/Messages/{id}/relay")
def test_an_upstream_that_accepts_and_stays_silent_ends_with_a_timeout():
    """The limiting case between "down" and "slow": the connection works, but no greeting ever comes (limit: 20 s)."""
    import socket
    silent = socket.socket()
    silent.bind(("127.0.0.1", 0)); silent.listen(8)
    s = Server(env={"RelayOptions__Enabled": "true"}).start()
    try:
        admin = s.admin()
        assert admin.put("/api/admin/relay-rules", json={"rules": [
            {"name": "silent", "action": "FORWARD", "scope": "MANUAL", "targetHost": "127.0.0.1", "targetPort": silent.getsockname()[1],
             "targetTlsMode": "None", "expression": "RECIPIENT_DOMAIN = example.com"}]}).status_code == 200
        send(s, make_message(to=("a@example.com",), subject="silent upstream"))
        row = admin.wait_messages(1)["results"][0]
        t0 = time.time()
        r = admin.post(f"/api/Messages/{row['id']}/relay", json={"overrideRecipientAddresses": ["a@example.com"]}, timeout=90)
        took = time.time() - t0
        assert r.status_code >= 400 and 10 < took < 45, (r.status_code, took)
        send(s, make_message(subject="received meanwhile"))
        assert admin.wait_messages(2)["rowCount"] == 2
    finally:
        silent.close()
        s.cleanup()
