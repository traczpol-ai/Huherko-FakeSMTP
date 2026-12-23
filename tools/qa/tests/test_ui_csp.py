"""The panel Content-Security-Policy is enforced (RA-009): the header is a blocking one by default, it can go back to report-only by a
setting, and a walk through every panel screen, a message with an HTML body in the sandboxed preview, the themes, the settings, the
export wizard, the Wiki and the API Browser produces no violation (neither a `securitypolicyviolation` event nor a CSP console error)."""
import os
import re
import time
from pathlib import Path

import pytest
import requests

from harness import ADMIN_PASSWORD, ADMIN_USER, Server, make_message, send

playwright = pytest.importorskip("playwright.sync_api")
from playwright.sync_api import expect, sync_playwright  # noqa: E402

pytestmark = pytest.mark.layer("ui")
CHROME = os.environ.get("CHROMIUM_PATH") or next((p for p in (
    "/opt/pw-browsers/chromium-1243/chrome-linux64/chrome", "/opt/pw-browsers/chromium/chrome-linux64/chrome") if os.path.exists(p)), None)
SHOTS = Path(os.environ.get("QA_SHOTS", "/tmp/qa-shots")); SHOTS.mkdir(parents=True, exist_ok=True)
expect.set_options(timeout=8000)
ROWS = "#pane-messages .el-table__row"
ROUTES = ["messages", "sessions", "serverlog", "users", "user-groups", "object-groups", "listeners", "tls-certificate", "relay-rules", "audit",
          "message-reads", "diagnostics", "branding", "entra", "export-access", "api-tokens", "api-browser", "wiki", "wiki/screen-overview",
          "wiki/server-settings", "wiki/api-overview", "wiki/changelog", "wiki/user", "passkeys"]
# Listens for violations before any page script runs, in every frame (the preview frame included).
LISTENER = "window.__csp = window.__csp || []; document.addEventListener('securitypolicyviolation', e => window.__csp.push(e.effectiveDirective + ' ' + e.blockedURI + ' ' + e.sourceFile));"


@pytest.fixture(scope="module")
def srv():
    s = Server().start()
    api = s.admin()
    send(s, make_message(sender="a@csp.test", to=("r@csp.test",), subject="CSP html", text="plain zażółć",
                         html_body='<p style="color:#036">styled <b>body</b></p><img src="https://remote.example/pixel.png"><a href="https://example.com/">link</a>',
                         attachments=[("report.txt", b"attachment", "text", "plain")]))
    send(s, make_message(sender="b@csp.test", to=("r@csp.test",), subject="CSP plain", text="only text"))
    api.wait_messages(2)
    yield s
    s.cleanup()


@pytest.fixture(scope="module")
def browser():
    with sync_playwright() as p:
        name = os.environ.get("QA_BROWSER", "chromium")
        if name == "chromium":
            b = p.chromium.launch(executable_path=CHROME, args=["--no-sandbox"]) if CHROME else p.chromium.launch(args=["--no-sandbox"])
        else:
            b = getattr(p, name).launch()
        yield b
        b.close()


@pytest.fixture()
def page(browser, srv):
    ctx = browser.new_context(viewport={"width": 1280, "height": 800}, accept_downloads=True)
    ctx.add_init_script(LISTENER)
    pg = ctx.new_page()
    pg.console_csp = []
    pg.on("console", lambda m: pg.console_csp.append(m.text) if re.search(r"Content.Security.Policy|violates the following|Refused to", m.text, re.I) else None)
    pg.base = srv.base
    yield pg
    ctx.close()


def violations(pg):
    found = list(pg.console_csp)
    for frame in pg.frames:
        try:
            found += frame.evaluate("window.__csp || []")
        except Exception:
            pass  # a frame that navigated away
    return found


def login(pg):
    pg.goto(pg.base + "/#/login")
    pg.fill("#login-username", ADMIN_USER)
    pg.fill("#login-password", ADMIN_PASSWORD)
    pg.click("#login-submit")
    expect(pg.locator("#maintabs")).to_be_visible()


@pytest.mark.covers("UI.csp_enforced", "OBS.csp_report_endpoint")
def test_panel_csp_header_is_enforcing_by_default(srv):
    for path in ("/", "/index.html", "/splash-theme.js", "/api/Version"):
        r = requests.get(srv.base + path)
        assert "script-src 'self'" in r.headers.get("Content-Security-Policy", ""), (path, dict(r.headers))
        assert "Content-Security-Policy-Report-Only" not in r.headers, path


@pytest.mark.covers("UI.csp_enforced")
@pytest.mark.parametrize("mode,header,absent", [("ReportOnly", "Content-Security-Policy-Report-Only", "Content-Security-Policy"),
                                                ("Off", None, "Content-Security-Policy")])
def test_panel_csp_can_go_back_to_report_only_or_off(mode, header, absent):
    s = Server(env={"ServerOptions__ContentSecurityPolicyMode": mode}).start()
    try:
        r = requests.get(s.base + "/")
        assert absent not in r.headers
        assert (header in r.headers) if header else ("Content-Security-Policy-Report-Only" not in r.headers)
    finally:
        s.cleanup()


@pytest.mark.covers("UI.csp_enforced", "UI.navigation", "UI.api_browser_wiki")
def test_every_panel_route_has_no_csp_violation(page):
    login(page)
    for route in ROUTES:
        page.goto(f"{page.base}/#/{route}")
        page.wait_for_load_state("networkidle")
        expect(page.locator("#maintabs")).to_be_visible()
        page.wait_for_timeout(300)
    assert violations(page) == []


@pytest.mark.covers("UI.csp_enforced", "UI.open_message", "UI.message_tabs")
def test_message_preview_tabs_and_attachments_have_no_csp_violation(page):
    login(page)
    expect(page.locator(ROWS).first).to_be_visible()
    for subject in ("CSP html", "CSP plain"):
        page.locator(ROWS, has_text=subject).first.click()
        expect(page.get_by_text(subject).first).to_be_visible()
        for tab in ("HTML", "Plain", "Headers", "Source", "Raw", "Attachments"):
            loc = page.locator("div[class*='el-tabs__item']:visible", has_text=re.compile(tab, re.I))
            if loc.count():
                loc.first.click()
                page.wait_for_timeout(300)
    page.locator(ROWS, has_text="CSP html").first.click()
    html_tab = page.locator("div[class*='el-tabs__item']:visible", has_text=re.compile("HTML", re.I))
    if html_tab.count():
        html_tab.first.click()
    frame = page.locator("iframe.htmlview").first
    expect(frame).to_be_attached()
    page.wait_for_timeout(800)
    # The remote image of the message is stopped by the message's own sandbox policy, which is not a panel violation: report it separately.
    panel = [v for v in violations(page) if "remote.example" not in v]
    assert panel == [], panel


@pytest.mark.covers("UI.csp_enforced", "UI.theme_toggle", "UI.settings_dialog", "UI.export_wizard")
def test_themes_settings_and_export_wizard_have_no_csp_violation(page):
    login(page)
    expect(page.locator(ROWS).first).to_be_visible()
    page.get_by_role("button", name="Settings", exact=True).click()
    expect(page.locator(".el-dialog:visible").first).to_be_visible()
    sections = page.locator(".el-dialog:visible .settings-nav-item")   # the el-tabs headers are hidden, the sections are these buttons
    assert sections.count() >= 8, sections.count()
    for i in range(sections.count()):
        sections.nth(i).click()
        page.wait_for_timeout(200)
    page.keyboard.press("Escape")
    for _ in range(3):  # light / dark / light again
        page.locator("header button, .el-header button").first.click()
        page.wait_for_timeout(300)
    page.reload()                       # the flash-free theme script runs from a file, not inline
    expect(page.locator("#maintabs")).to_be_visible()
    page.get_by_role("button", name="Export").click()
    expect(page.locator(".el-dialog:visible, .el-drawer:visible").first).to_be_visible()
    page.wait_for_timeout(500)
    assert violations(page) == []


@pytest.mark.covers("UI.csp_enforced", "UI.login_logout")
def test_login_page_and_logout_have_no_csp_violation(page):
    page.goto(page.base + "/#/login")
    expect(page.locator("#login-username")).to_be_visible()
    page.wait_for_timeout(500)
    login(page)
    page.locator(".el-header .el-dropdown .el-button").click()
    expect(page.locator("#logout-menuitem")).to_be_visible()
    page.locator("#logout-menuitem").click()
    expect(page.locator("#login-username")).to_be_visible()
    assert violations(page) == []
