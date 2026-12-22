"""Passkeys in a real browser with Chromium's virtual authenticator (stage 11; before that the panel form was NOT TESTED).

A virtual authenticator performs the real WebAuthn exchange, so the server verifies real attestations and signatures.
WebAuthn needs a domain name: the panel is opened as http://localhost, not as 127.0.0.1.
"""
import json
import uuid

import pytest

from harness import Server
from test_ui_forms import CHROME, USER_PASSWORD, new_user, wait

pytest.importorskip("playwright.sync_api")
from playwright.sync_api import Error as PlaywrightError, expect, sync_playwright  # noqa: E402

pytestmark = pytest.mark.layer("ui")


@pytest.fixture()
def env():
    # The virtual authenticator is not device bound evidence for the default policy, so synced passkeys are accepted here.
    s = Server(env={"Passkeys__RequireDeviceBound": "false"}).start()
    yield s, s.admin()
    s.cleanup()


@pytest.fixture()
def browser_page(env):
    s, _ = env
    with sync_playwright() as p:
        b = p.chromium.launch(executable_path=CHROME, args=["--no-sandbox"]) if CHROME else p.chromium.launch(args=["--no-sandbox"])
        ctx = b.new_context(viewport={"width": 1400, "height": 900})
        page = ctx.new_page()
        page.base = f"http://localhost:{s.http_port}"
        cdp = ctx.new_cdp_session(page)
        cdp.send("WebAuthn.enable")
        page.authenticator = cdp.send("WebAuthn.addVirtualAuthenticator", {"options": {
            "protocol": "ctap2", "transport": "internal", "hasResidentKey": True, "hasUserVerification": True,
            "isUserVerified": True, "automaticPresenceSimulation": True}})["authenticatorId"]
        page.cdp = cdp
        yield page
        b.close()


def credentials(page):
    return page.cdp.send("WebAuthn.getCredentials", {"authenticatorId": page.authenticator})["credentials"]


def api_status(page):
    """As the panel asks: with its cookies and the browser's own Sec-Fetch headers."""
    try:
        return page.evaluate("fetch('/api/Messages', {cache: 'no-store'}).then(r => r.status)")
    except PlaywrightError:   # the panel navigated (for example to the sign-in page) during the call: no answer
        return 0


def call(page, method, path):
    return page.evaluate("""async ([method, path]) => {
        const token = decodeURIComponent((document.cookie.match(/XSRF-TOKEN=([^;]+)/) ?? [])[1] ?? "");
        const r = await fetch(path, {method, headers: {"X-XSRF-TOKEN": token}});
        return {status: r.status, text: await r.text()};
    }""", [method, path])


@pytest.mark.covers("UI.passkeys_form", "POST /api/account/passkeys/options", "POST /api/account/passkeys", "GET /api/account/passkeys",
                    "DELETE /api/account/passkeys/{id}", "POST /api/account/login/passkey", "DELETE /api/admin/users/{id}/passkeys")
def test_passkey_is_registered_then_required_at_sign_in_and_removed(env, browser_page):
    s, admin = env
    page = browser_page
    user = new_user(admin, "keyuser")
    assert admin.put(f"/api/admin/users/{user['id']}", json={"passkeyRequired": True}).status_code == 200

    # 1. The password alone does not open the mailbox: the user has to register a passkey first.
    page.goto(page.base + "/#/login")
    page.fill("#login-username", "keyuser")
    page.fill("#login-password", USER_PASSWORD)
    page.click("#login-submit")
    page.fill("#ps-name", "Test key")
    wait(lambda: api_status(page) in (401, 403), "no access before the registration")
    page.get_by_role("button", name="Register passkey").click()
    expect(page.locator("#maintabs")).to_be_visible(timeout=15000)
    assert len(credentials(page)) == 1
    wait(lambda: api_status(page) == 200, "signed in")

    # The key is listed; the only key of an account that needs one cannot be removed by the user.
    keys = call(page, "GET", "/api/account/passkeys")
    assert keys["status"] == 200 and "Test key" in keys["text"], keys
    key_id = json.loads(keys["text"])["passkeys"][0]["id"]
    assert call(page, "DELETE", f"/api/account/passkeys/{uuid.uuid4()}")["status"] == 404
    assert call(page, "DELETE", f"/api/account/passkeys/{key_id}")["status"] in (400, 409)
    assert len(json.loads(call(page, "GET", "/api/account/passkeys")["text"])["passkeys"]) == 1

    # 2. At the next sign-in the password is only the first step.
    page.context.clear_cookies()
    page.goto("about:blank")
    page.goto(page.base + "/#/login")
    page.fill("#login-username", "keyuser")
    page.fill("#login-password", USER_PASSWORD)
    page.cdp.send("WebAuthn.setUserVerified", {"authenticatorId": page.authenticator, "isUserVerified": False})   # wrong finger or PIN
    page.click("#login-submit")
    page.wait_for_timeout(1500)
    assert api_status(page) in (401, 403), "signed in without the second factor"
    page.cdp.send("WebAuthn.setUserVerified", {"authenticatorId": page.authenticator, "isUserVerified": True})
    page.goto("about:blank")
    page.goto(page.base + "/#/login")
    page.fill("#login-username", "keyuser")
    page.fill("#login-password", USER_PASSWORD)
    page.click("#login-submit")
    expect(page.locator("#maintabs")).to_be_visible(timeout=15000)

    # 3. A reset by the administrator removes the key and ends the session.
    assert admin.delete(f"/api/admin/users/{user['id']}/passkeys").status_code == 200
    wait(lambda: api_status(page) in (401, 403), "the session ends after the reset")
