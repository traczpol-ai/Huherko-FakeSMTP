"""The panel Content-Security-Policy is enforced (RA-009): the header is a blocking one by default, it can go back to report-only by a
setting, and a walk through every panel screen, a message with an HTML body in the sandboxed preview, the themes, the settings, the
export wizard, the Wiki and the API Browser produces no violation (neither a `securitypolicyviolation` event nor a CSP console error)."""
import os
import re
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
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
    s = Server(env={"RelayOptions__Enabled": "true"}).start()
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


@pytest.mark.covers("UI.csp_enforced")
def test_panel_policy_has_no_inline_styles_and_no_foreign_hosts(srv):
    """The two findings of the ZAP baseline (wildcard directive, style-src unsafe-inline) stay fixed."""
    r = requests.get(srv.base + "/")
    csp = r.headers["Content-Security-Policy"]
    assert "unsafe" not in csp and "http:" not in csp and "https:" not in csp and "*" not in csp, csp
    assert "style=" not in r.text and "<style" not in r.text


@pytest.mark.covers("UI.csp_enforced")
@pytest.mark.parametrize("query,remote", [("", False), ("?remote=1", True), ("?remote=0", False)])
def test_preview_host_page_has_its_own_policy_without_scripts(srv, query, remote):
    r = requests.get(srv.base + "/preview-frame.html" + query)
    csp = r.headers["Content-Security-Policy"]
    assert r.status_code == 200 and "<script" not in r.text
    assert "X-Frame-Options" not in r.headers  # frame-ancestors replaces it
    assert "default-src 'none'" in csp and "script-src 'none'" in csp and "frame-ancestors 'self'" in csp
    assert ("https:" in csp) is remote, csp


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


@pytest.fixture()
def image_host():
    """A second web server on this computer: another origin than the panel, which records what a message asks for."""
    asked = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            asked.append(self.path)
            self.send_response(200)
            self.send_header("Content-Type", "image/svg+xml")
            self.end_headers()
            self.wfile.write(b'<svg xmlns="http://www.w3.org/2000/svg" width="7" height="7"/>')

        def log_message(self, *args):
            pass

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    yield asked, server.server_address[1]
    server.shutdown()


def open_html(page, subject):
    page.locator(ROWS, has_text=subject).first.click()
    page.locator("div[class*='el-tabs__item']:visible", has_text=re.compile("View")).first.click()
    html_tab = page.locator("div[class*='el-tabs__item']:visible", has_text=re.compile("HTML"))
    html_tab.first.click()
    return page.frame_locator("iframe.htmlview").first.frame_locator("#message")


@pytest.mark.covers("UI.csp_enforced", "UI.open_message")
def test_message_keeps_its_styles_and_remote_images_load_only_without_the_sanitiser(page, srv, image_host):
    asked, port = image_host
    send(srv, make_message(sender="c@csp.test", to=("r@csp.test",), subject="CSP remote", text="plain",
                           html_body=f'<p style="color:#036">styled</p><img src="http://127.0.0.1:{port}/pixel.png">'))
    login(page)
    message = open_html(page, "CSP remote")
    expect(message.locator("p")).to_have_css("color", "rgb(0, 51, 102)")
    page.wait_for_timeout(500)
    assert asked == []
    # the message has an opaque origin and no scripts
    sandbox = page.frame_locator("iframe.htmlview").first.locator("#message").get_attribute("sandbox")
    assert sandbox == "allow-popups allow-popups-to-escape-sandbox"

    page.locator(".el-alert--warning:visible button", has_text="Disable").click()
    image = message.locator("img[src$='/pixel.png']")
    expect(image).to_be_attached()
    expect(message.locator("p")).to_have_css("color", "rgb(0, 51, 102)")
    page.wait_for_timeout(800)
    assert asked and image.evaluate("i => i.naturalWidth") == 7
    assert violations(page) == []


@pytest.mark.covers("UI.csp_enforced", "UI.message_tabs")
def test_source_editor_works_without_inline_styles(page):
    login(page)
    page.locator(ROWS, has_text="CSP html").first.click()
    page.locator("div[class*='el-tabs__item']:visible", has_text=re.compile("Source")).first.click()
    editor = page.locator(".ace_editor:visible").first
    expect(editor).to_be_visible()
    expect(editor).to_have_css("position", "relative")
    expect(editor.locator(".ace_gutter")).to_have_css("position", "absolute")
    assert page.locator("style").count() == 0, "a library added an inline <style>"
    assert violations(page) == []


@pytest.mark.covers("UI.csp_enforced")
def test_api_documentation_page_has_no_csp_violation(page):
    login(page)
    page.goto(page.base + "/api/index.html")
    expect(page.locator("#swagger-ui .opblock-tag").first).to_be_visible()
    expect(page.locator("#swagger-ui .title").first).to_contain_text("FakeSMTP")
    page.locator("#swagger-ui .opblock-tag").first.click()
    page.wait_for_timeout(500)
    assert violations(page) == []


@pytest.mark.covers("UI.csp_enforced", "OBS.csp_report_endpoint")
def test_browser_reports_a_violation_to_the_server(page):
    """csp-report.js sends it, so the report arrives over plain HTTP too, where browsers have no Reporting API."""
    login(page)
    # the browser can send a report of its own (Reporting API) as well, in another format; WebKit gives it the same content type
    with page.expect_request(lambda r: r.url.endswith("/csp-report") and '"csp-report"' in (r.post_data or "")) as sent:
        page.evaluate("""() => {
            const style = document.createElement("style");
            style.textContent = "body { outline: 0 }";
            document.head.appendChild(style);
        }""")
    report = sent.value.post_data_json["csp-report"]
    assert report["effective-directive"].startswith("style-src") and report["blocked-uri"] == "inline", report
    assert sent.value.response().status == 204


@pytest.mark.covers("UI.open_message")
def test_lists_and_message_give_no_console_warning(page):
    seen = []
    # Firefox says this about every page with a scroll handler that moves something; it is a hint, nothing is wrong
    hint = "scroll-linked positioning effect"
    page.on("console", lambda m: seen.append(m.text) if m.type in ("warning", "error") and hint not in m.text else None)
    login(page)
    page.locator(ROWS, has_text="CSP html").first.click()
    expect(page.locator("iframe.htmlview").first).to_be_visible()
    page.goto(page.base + "/#/sessions")
    expect(page.locator("#pane-sessions .el-table__row, #pane-sessionslog .el-table__row").first).to_be_visible()
    page.wait_for_timeout(500)
    assert seen == []


@pytest.mark.covers("UI.csp_enforced")
def test_reply_to_a_styled_message_has_no_csp_violation(page, srv):
    # the Reply button works only while relay is on and a rule has a server; nothing is sent here
    srv.admin().put("/api/admin/relay-rules", json={"rules": [{"name": "csp reply", "action": "FORWARD", "scope": "MANUAL", "targetHost": "127.0.0.1",
                    "targetPort": 9, "targetTlsMode": "None", "expression": "SENDER_DOMAIN = csp.test"}]}).raise_for_status()
    send(srv, make_message(sender="c@csp.test", to=("r@csp.test",), subject="CSP reply", text="plain", html_body='<p style="color:#036">quoted text</p>'))
    login(page)
    page.locator(ROWS, has_text="CSP reply").first.click()
    page.get_by_role("button", name="Reply", exact=True).first.click()
    editor = page.locator(".el-dialog:visible .ql-editor")
    expect(editor).to_contain_text("quoted text")
    expect(editor.locator("span", has_text="quoted text").first).to_have_css("color", "rgb(0, 51, 102)")
    assert violations(page) == []


@pytest.mark.covers("UI.csp_enforced")
def test_styles_of_pasted_text_stay_in_the_editor(page):
    login(page)
    page.locator(ROWS).first.click()
    page.get_by_role("button", name="Compose").click()
    editor = page.locator(".el-dialog:visible .ql-editor")
    editor.click()
    editor.evaluate("""e => {
        const data = new DataTransfer();
        data.setData("text/html", '<span style="color:#036">pasted text</span>');
        data.setData("text/plain", "pasted text");
        const event = new ClipboardEvent("paste", { clipboardData: data, bubbles: true, cancelable: true });
        if (!event.clipboardData?.getData("text/html")) Object.defineProperty(event, "clipboardData", { value: data });
        e.dispatchEvent(event);
    }""")
    expect(editor.locator("span", has_text="pasted text").first).to_have_css("color", "rgb(0, 51, 102)")
    assert violations(page) == []
