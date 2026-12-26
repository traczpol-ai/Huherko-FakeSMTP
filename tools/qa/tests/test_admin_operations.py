"""Administrator operations that no HTTP test called before stage 11: Entra ID configuration, relay rule dry run, TLS certificate."""
import subprocess
import time
import uuid

import pytest

from harness import Api, Server

pytestmark = pytest.mark.layer("api")
TENANT = "11111111-2222-3333-4444-555555555555"


@pytest.fixture(scope="module")
def own():
    s = Server().start()
    yield s
    s.cleanup()


@pytest.fixture(scope="module")
def adm(own):
    return own.admin()


@pytest.mark.covers("GET /api/admin/entra/settings", "PUT /api/admin/entra/settings", "PUT /api/admin/entra/tenants/{id}",
                    "POST /api/admin/entra/tenants/{id}/test", "GET /api/admin/entra/links", "PUT /api/admin/entra/links/{userId}",
                    "DELETE /api/admin/entra/links/{userId}", "GET /api/account/entra/status")
def test_entra_configuration_tenant_link_and_settings(adm):
    assert adm.get("/api/admin/entra/settings").json()["localLoginEnabled"] is True
    # Password sign-in cannot be switched off while there is no other way in.
    assert adm.put("/api/admin/entra/settings", json={"localLoginEnabled": False}).status_code == 400
    body = {"name": "Contoso", "tenantId": TENANT, "clientId": str(uuid.uuid4()), "isEnabled": False}
    r = adm.post("/api/admin/entra/tenants", json=body)
    assert r.status_code == 200, r.text
    tid = r.json()["id"]
    r = adm.put(f"/api/admin/entra/tenants/{tid}", json={**body, "name": "Contoso 2", "isEnabled": True})
    assert r.status_code == 200 and r.json()["name"] == "Contoso 2" and r.json()["isEnabled"] is True
    assert adm.put(f"/api/admin/entra/tenants/{tid}", json={**body, "tenantId": "not-a-guid"}).status_code == 400
    assert adm.put(f"/api/admin/entra/tenants/{uuid.uuid4()}", json=body).status_code == 404
    status = adm.get("/api/account/entra/status")
    assert status.status_code == 200 and "Contoso 2" in status.text and body["clientId"] not in status.text

    user = adm.create_user("entrauser")
    r = adm.put(f"/api/admin/entra/links/{user['id']}", json={"tenantId": TENANT, "expectedUpn": "entrauser@example.com"})
    assert r.status_code == 200, r.text
    assert [x["userId"] for x in adm.get("/api/admin/entra/links").json()] == [user["id"]]
    assert adm.put(f"/api/admin/entra/links/{uuid.uuid4()}", json={"tenantId": TENANT, "expectedUpn": "a@example.com"}).status_code == 404
    assert adm.delete(f"/api/admin/entra/links/{user['id']}").status_code == 204
    assert adm.delete(f"/api/admin/entra/links/{user['id']}").status_code == 404   # repeated
    # No Microsoft tenant is reachable in the test: the check must answer, with a reason, and not with an error status.
    r = adm.post(f"/api/admin/entra/tenants/{tid}/test")
    assert r.status_code == 200 and r.json()["succeeded"] is False and r.json()["message"]
    assert adm.delete(f"/api/admin/entra/tenants/{tid}").status_code == 204


@pytest.mark.covers("GET /api/admin/entra/setup", "POST /api/admin/entra/setup", "POST /api/admin/entra/setup/{id}/progress",
                    "DELETE /api/admin/entra/setup/{id}")
def test_entra_setup_checks_its_input_before_it_contacts_microsoft(adm):
    info = adm.get("/api/admin/entra/setup").json()
    assert set(info) == {"codeSignInAvailable", "redirectUri"}
    for uri in (None, "http://mail.example/api/account/entra/callback", "https://mail.example/other"):
        assert adm.post("/api/admin/entra/setup", json={"redirectUri": uri}).status_code == 400
    assert adm.post(f"/api/admin/entra/setup/{uuid.uuid4()}/progress").status_code == 404
    assert adm.delete(f"/api/admin/entra/setup/{uuid.uuid4()}").status_code == 204
    assert adm.get("/api/admin/entra/tenants").json() == []


@pytest.mark.covers("GET /api/account/entra/login", "GET /api/account/entra/callback")
def test_entra_sign_in_without_a_tenant_or_with_a_forged_state_signs_nobody_in(own):
    s = Api.bearer(own, "none").s
    s.headers.clear()
    for path, params in (("/api/account/entra/login", {}), ("/api/account/entra/login", {"tenant": str(uuid.uuid4())}),
                         ("/api/account/entra/callback", {}), ("/api/account/entra/callback", {"code": "x", "state": "forged"}),
                         ("/api/account/entra/callback", {"error": "x" * 5000, "state": ""})):
        r = s.get(own.base + path, params=params, allow_redirects=False, timeout=30)
        assert r.status_code < 500, (path, r.status_code)
        location = r.headers.get("Location", "")
        assert not location.startswith(("http://", "https://", "//")) or location.startswith(own.base), location   # no open redirect
        assert s.get(own.base + "/api/Messages").status_code == 401


@pytest.mark.covers("GET /api/admin/relay-rules/types", "POST /api/admin/relay-rules/test")
def test_relay_rule_dry_run_matches_the_rules_and_sends_nothing(adm):
    types = adm.get("/api/admin/relay-rules/types").json()
    assert "SENDER_DOMAIN" in types["conditionTypes"] and {"FORWARD", "REDIRECT", "BLOCK"} <= set(types["actions"])
    rule = {"name": "partner", "action": "FORWARD", "targetHost": "relay.example.test", "expression": "SENDER_DOMAIN = example.com"}
    ask = {"sender": "a@example.com", "recipients": ["b@example.org"], "clientIp": "192.0.2.1", "mode": "AUTOMATIC", "rules": [rule]}
    r = adm.post("/api/admin/relay-rules/test", json=ask)
    assert r.status_code == 200, r.text
    assert "partner" in r.text
    r = adm.post("/api/admin/relay-rules/test", json={**ask, "sender": "a@other.example"})
    assert r.status_code == 200 and "partner" not in r.text   # no default rule
    for broken in ({**rule, "expression": "SENDER_DOMAIN ="}, {**rule, "action": "EXPLODE"}, {**rule, "targetHost": ""}):
        assert adm.post("/api/admin/relay-rules/test", json={**ask, "rules": [broken]}).status_code == 400, broken
    assert adm.get("/api/admin/relay-rules").json()["rules"] == []   # a dry run stores nothing


def wait_for(condition, timeout=10):
    end = time.time() + timeout
    while not condition():
        assert time.time() < end, "the change is not visible"
        time.sleep(0.1)


def pfx(folder, days="30", password="Pfx-Pass-1"):
    key, crt, out = (str(folder / n) for n in ("k.pem", "c.pem", "c.pfx"))
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", key, "-out", crt, "-days", days,
                    "-subj", "/CN=mail.example.test", "-addext", "subjectAltName=DNS:mail.example.test"], check=True, capture_output=True)
    subprocess.run(["openssl", "pkcs12", "-export", "-inkey", key, "-in", crt, "-out", out, "-passout", "pass:" + password], check=True, capture_output=True)
    return (folder / "c.pfx").read_bytes()


@pytest.mark.covers("GET /api/admin/tls-certificate", "POST /api/admin/tls-certificate", "DELETE /api/admin/tls-certificate",
                    "POST /api/admin/tls-certificate/validate", "PUT /api/admin/tls-certificate/web")
def test_tls_certificate_is_validated_replaced_and_restored(adm, tmp_path):
    base = "/api/admin/tls-certificate"
    before = adm.get(base)
    assert before.status_code == 200
    good = pfx(tmp_path)

    def upload(path, content, password="Pfx-Pass-1"):
        return adm.post(path, files={"File": ("c.pfx", content, "application/x-pkcs12")}, data={"Password": password})

    r = upload(base + "/validate", good)
    assert r.status_code == 200 and "mail.example.test" in r.text, r.text
    assert "mail.example.test" not in adm.get(base).text, "validation must not change the certificate"
    for content, password in ((good, "wrong"), (b"", "x"), (b"not a certificate", "x"), (good[:200], "Pfx-Pass-1")):
        assert upload(base, content, password).status_code == 400
    assert upload(base, b"0" * (6 * 1024 * 1024)).status_code in (400, 413)   # over the size limit
    wait_for(lambda: "mail.example.test" not in adm.get(base).text)

    r = upload(base, good)
    if r.status_code == 409:   # an instance without an editable data directory; not the case in this suite
        pytest.fail(r.text)
    assert r.status_code == 200, r.text
    wait_for(lambda: "mail.example.test" in adm.get(base).text)   # the settings file is read again after a moment
    now = adm.get(base).text
    assert "Pfx-Pass-1" not in now and "PRIVATE" not in now
    # Redirecting to HTTPS without a usable https address would lock the administrator out.
    for change in ({"enabled": True, "redirect": True}, {"enabled": True, "redirect": True, "httpsUrl": "http://*:8443"}):
        assert adm.put(base + "/web", json=change).status_code == 400, change
    r = adm.put(base + "/web", json={"enabled": False, "redirect": True})
    assert r.status_code == 200 and r.json()["status"]["webHttpsRedirect"] is False, r.text
    assert adm.put(base + "/web", json={"enabled": False, "redirect": False}).status_code == 200
    assert adm.delete(base).status_code == 200
    wait_for(lambda: "mail.example.test" not in adm.get(base).text)
