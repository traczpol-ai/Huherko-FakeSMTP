"""Relay rules edited through the real panel form (not the API): the request the panel builds must carry the typed expression.

Regression: the panel once built its save request without the `expression` field, so every rule reached the server with no
conditions ("A rule must have at least one condition") and every API test stayed green because they all send JSON directly.
"""
import os
import time
from pathlib import Path

import pytest

from harness import ADMIN_PASSWORD, ADMIN_USER, Server, SmtpSink, make_message, send

playwright = pytest.importorskip("playwright.sync_api")
from playwright.sync_api import expect, sync_playwright  # noqa: E402

pytestmark = pytest.mark.layer("ui")
CHROME = os.environ.get("CHROMIUM_PATH") or next((p for p in (
    "/opt/pw-browsers/chromium-1243/chrome-linux64/chrome", "/opt/pw-browsers/chromium/chrome-linux64/chrome") if os.path.exists(p)), None)
SHOTS = Path(os.environ.get("QA_SHOTS", "/tmp/qa-shots")); SHOTS.mkdir(parents=True, exist_ok=True)
expect.set_options(timeout=8000)

# Typed exactly as an administrator would: with and without spaces around "=", quoted and bare.
EXPRESSIONS = [
    "SENDER_EMAIL = user@example.com",
    "SENDER_EMAIL=user@example.com",
    'SENDER_EMAIL = "user@example.com"',
    'SENDER_EMAIL="user@example.com"',
]


@pytest.fixture(scope="module")
def env():
    sink = SmtpSink()
    s = Server(env={"RelayOptions__Enabled": "true"}).start()
    yield s, s.admin(), sink
    sink.close()
    s.cleanup()


@pytest.fixture(scope="module")
def browser():
    with sync_playwright() as p:
        name = os.environ.get("QA_BROWSER", "chromium")   # chromium | firefox | webkit, as in test_ui.py
        if name == "chromium":
            b = p.chromium.launch(executable_path=CHROME, args=["--no-sandbox"]) if CHROME else p.chromium.launch(args=["--no-sandbox"])
        else:
            b = getattr(p, name).launch()
        yield b
        b.close()


def wait(cond, what, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        if cond():
            return
        time.sleep(0.1)
    raise AssertionError(what)


@pytest.mark.covers("UI.relay_rules_form", "PUT /api/admin/relay-rules", "GET /api/admin/relay-rules")
@pytest.mark.parametrize("expression", EXPRESSIONS)
def test_rule_created_in_the_form_is_saved_with_its_expression_and_relays(browser, env, expression):
    s, admin, sink = env
    admin.put("/api/admin/relay-rules", json={"rules": []})
    sink.messages.clear()
    ctx = browser.new_context(viewport={"width": 1280, "height": 900})
    pg = ctx.new_page()
    errors = []
    pg.on("pageerror", lambda e: errors.append(str(e)))
    try:
        pg.goto(s.base + "/#/login")
        pg.fill("#login-username", ADMIN_USER)
        pg.fill("#login-password", ADMIN_PASSWORD)
        pg.click("#login-submit")
        expect(pg.locator("#maintabs")).to_be_visible()

        pg.goto(s.base + "/#/relay-rules")
        expect(pg.locator("#relay-rules-empty")).to_be_visible()
        pg.click("#relay-rules-add")
        pg.fill("#relay-rule-name-0", "Panel rule")
        pg.fill("#relay-rule-expression-0", expression)
        pg.fill("#relay-rule-host-0", "127.0.0.1")
        pg.fill("#relay-rule-port-0", str(sink.port))
        pg.locator(".el-select:has(#relay-rule-tls-0)").click()
        pg.locator(".el-select-dropdown__item", has_text="TLS: None").click()
        pg.click("#relay-rules-save")
        pg.locator(".el-message-box__btns .el-button--primary").click()   # "External relay is ON ... Continue?"

        # Saved: no unsaved marker, no error under the rule, banner not shown.
        expect(pg.locator("#relay-rules-dirty")).to_have_count(0)
        expect(pg.locator("#relay-rule-0 .relay-error")).to_have_count(0)
        pg.screenshot(path=str(SHOTS / "relay-rules-form-saved.png"), full_page=True)

        # What the server stored (read through the API, independent of the panel).
        rules = admin.get("/api/admin/relay-rules").json()["rules"]
        assert len(rules) == 1, rules
        assert rules[0]["name"] == "Panel rule" and rules[0]["targetHost"] == "127.0.0.1" and rules[0]["targetPort"] == sink.port
        stored = rules[0]["expression"].replace(" ", "").replace('"', "").lower()
        assert stored == "sender_email=user@example.com", rules[0]["expression"]

        # A reload of the panel shows the stored rule with its expression.
        pg.reload()
        expect(pg.locator("#relay-rule-expression-0")).to_have_value(rules[0]["expression"])

        # And the rule really decides: a matching message leaves, a non-matching one does not.
        send(s, make_message(sender="user@example.com", to=("dest@ext.test",), subject="matches the panel rule", text="hello"))
        wait(lambda: len(sink.messages) == 1, "the message matching the rule was relayed to the upstream server")
        assert sink.messages[0]["from"] == "user@example.com" and sink.messages[0]["to"] == ["dest@ext.test"]
        send(s, make_message(sender="other@example.com", to=("dest2@ext.test",), subject="no rule matches", text="hello"))
        time.sleep(2)
        assert len(sink.messages) == 1, "a message that matches no rule must not leave"
        assert not errors, errors
    finally:
        ctx.close()
