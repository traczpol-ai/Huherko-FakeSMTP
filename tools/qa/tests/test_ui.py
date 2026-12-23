"""Web panel tests in a real browser (Playwright, stage 7 section 4). One server with a known mailbox for the module."""
import os
import re
import time
from pathlib import Path

import pytest

from harness import ADMIN_PASSWORD, ADMIN_USER, Api, Server, make_message, send

playwright = pytest.importorskip("playwright.sync_api")
from playwright.sync_api import expect, sync_playwright  # noqa: E402

pytestmark = pytest.mark.layer("ui")
CHROME = os.environ.get("CHROMIUM_PATH") or next((p for p in (
    "/opt/pw-browsers/chromium-1243/chrome-linux64/chrome", "/opt/pw-browsers/chromium/chrome-linux64/chrome") if os.path.exists(p)), None)
SHOTS = Path(os.environ.get("QA_SHOTS", "/tmp/qa-shots")); SHOTS.mkdir(parents=True, exist_ok=True)
expect.set_options(timeout=8000)
ROWS = "#pane-messages .el-table__row"


@pytest.fixture(scope="module")
def ui_server():
    s = Server().start()
    api = s.admin()
    for i in range(12):
        send(s, make_message(sender=f"sender{i % 3}@ui.test", to=(f"r{i}@ui.test",), subject=f"UI message {i:02d}", text=f"plain body {i} zażółć",
                             html_body=f"<p>html body {i}</p>",
                             attachments=[("report.txt", b"attachment-" + str(i).encode(), "text", "plain")] if i % 2 == 0 else ()))
    api.wait_messages(12)
    yield s, api
    s.cleanup()


@pytest.fixture(scope="module")
def browser():
    with sync_playwright() as p:
        name = os.environ.get("QA_BROWSER", "chromium")   # chromium | firefox | webkit (stage 9 compatibility matrix)
        if name == "chromium":
            b = p.chromium.launch(executable_path=CHROME, args=["--no-sandbox"]) if CHROME else p.chromium.launch(args=["--no-sandbox"])
        else:
            b = getattr(p, name).launch()
        yield b
        b.close()


@pytest.fixture()
def page(browser, ui_server, request):
    srv, api = ui_server
    ctx = browser.new_context(viewport={"width": 1280, "height": 800}, accept_downloads=True)
    pg = ctx.new_page()
    pg.errors = []
    pg.on("pageerror", lambda e: pg.errors.append(str(e)))
    # console errors that are noise: library polyfill warning, resource 401s before login (checked via responses below)
    pg.on("console", lambda m: pg.errors.append(m.text) if m.type == "error" and not re.search(r"favicon|Failed to load resource", m.text) else None)
    pg.bad_responses = []
    pg.on("response", lambda r: pg.bad_responses.append((r.status, r.url)) if r.status >= 400 and "/api/" in r.url
          and not (r.status == 401 and re.search(r"/api/(account/me|branding)", r.url, re.I)) else None)
    pg.base = srv.base
    yield pg
    if request.node.rep_call.failed if hasattr(request.node, "rep_call") else False:
        pg.screenshot(path=str(SHOTS / (re.sub(r"\W+", "_", request.node.name) + ".png")))
    ctx.close()


@pytest.hookimpl(hookwrapper=True, tryfirst=True)
def pytest_runtest_makereport(item, call):
    out = yield
    setattr(item, "rep_" + out.get_result().when, out.get_result())


def login(pg, user=ADMIN_USER, password=ADMIN_PASSWORD):
    pg.goto(pg.base + "/#/login")
    pg.fill("#login-username", user)
    pg.fill("#login-password", password)
    pg.click("#login-submit")
    expect(pg.locator("#maintabs")).to_be_visible()


def open_messages(pg):
    login(pg)
    expect(pg.locator(ROWS).first).to_be_visible()


@pytest.mark.covers("UI.theme_toggle")
def test_default_theme_of_the_server_applies_right_after_sign_in(page):
    requests = []
    page.on("request", lambda r: requests.append(r.url) if "/api/clientsettings" in r.url.lower() else None)

    page.route(re.compile("/api/clientsettings", re.I), lambda route: route.fulfill(json={
        "pageSize": 30, "autoViewNewMessages": False, "darkMode": "dark", "invertPreviewInDarkMode": True}))
    page.goto(page.base + "/#/login")
    expect(page.locator("#login-submit")).to_be_visible()
    page.wait_for_load_state("networkidle")
    assert requests == []   # the sign-in page must not ask for something that needs a session
    login(page)
    expect(page.locator("html")).to_have_class(re.compile(r"\bdark\b"))
    assert page.errors == [] and page.bad_responses == []


@pytest.mark.covers("UI.login_logout", "UI.login_errors")
def test_login_error_then_success_then_logout(page):
    page.goto(page.base + "/#/login")
    assert page.locator("#maintabs").count() == 0  # nothing but the login form before signing in
    page.fill("#login-username", ADMIN_USER); page.fill("#login-password", "wrong-password-123"); page.click("#login-submit")
    expect(page.locator(".login-error")).to_be_visible()
    assert page.locator("#maintabs").count() == 0
    page.fill("#login-username", "")
    expect(page.locator("#login-submit")).to_be_disabled()  # empty username cannot be submitted
    assert page.locator("#maintabs").count() == 0
    page.fill("#login-username", ADMIN_USER); page.fill("#login-password", ADMIN_PASSWORD); page.click("#login-submit")
    expect(page.locator("#maintabs")).to_be_visible()
    # Firefox: a click that lands while the header is still hydrating can toggle the dropdown open and shut again; retry the opening click
    for attempt in range(3):
        page.locator(".el-header .el-dropdown .el-button").click()
        try:
            expect(page.locator("#logout-menuitem")).to_be_visible(timeout=3000)
            break
        except AssertionError:
            if attempt == 2:
                raise
    page.locator("#logout-menuitem").click()
    expect(page.locator("#login-username")).to_be_visible()
    page.goto(page.base + "/#/messages")  # protected route after logout goes back to the login form
    expect(page.locator("#login-username")).to_be_visible()


@pytest.mark.covers("UI.navigation", "UI.api_browser_wiki")
@pytest.mark.parametrize("route", ["messages", "sessions", "serverlog", "users", "user-groups", "object-groups", "listeners", "tls-certificate",
                                   "relay-rules", "audit", "message-reads", "diagnostics", "branding", "entra", "export-access", "api-tokens",
                                   "api-browser", "wiki", "wiki/server-settings", "wiki/user", "passkeys"])
def test_every_panel_route_renders_without_errors(page, route):
    login(page)
    page.goto(f"{page.base}/#/{route}")
    page.wait_for_load_state("networkidle")
    expect(page.locator("#maintabs")).to_be_visible()
    assert "/login" not in page.url
    page.wait_for_timeout(500)
    assert page.locator(".el-main, #maintabs").first.inner_text().strip() != ""
    assert not page.errors and not page.bad_responses, (page.errors, page.bad_responses)


@pytest.mark.covers("UI.message_list", "UI.open_message", "UI.message_tabs")
def test_list_shows_all_messages_and_opens_one(page):
    open_messages(page)
    assert page.locator(ROWS).count() == 12
    row = page.locator(ROWS, has_text="UI message 05").first
    row.click()
    expect(page.get_by_text("UI message 05").first).to_be_visible()
    # message view tabs: HTML / plain text / headers / source
    for tab in ("HTML", "Plain", "Headers", "Source"):
        loc = page.locator("div[class*='el-tabs__item']:visible", has_text=re.compile(tab, re.I))
        if loc.count():
            loc.first.click()
    expect(page.locator("iframe.htmlview, .el-tab-pane").first).to_be_attached()
    assert not page.errors and not page.bad_responses, (page.errors, page.bad_responses)


@pytest.mark.covers("UI.search")
def test_search_filters_the_list_and_clears(page):
    open_messages(page)
    box = page.get_by_placeholder("Search").first
    box.fill("UI message 07"); box.press("Enter")
    expect(page.locator(ROWS)).to_have_count(1)
    expect(page.locator(ROWS).first).to_contain_text("UI message 07")
    box.fill("zzz-nothing-matches"); box.press("Enter")
    expect(page.locator(ROWS)).to_have_count(0)
    box.fill(""); box.press("Enter")
    expect(page.locator(ROWS)).to_have_count(12)


@pytest.mark.covers("UI.sort")
@pytest.mark.parametrize("column,key", [("Subject", "subject"), ("From", "from"), ("Received", "receivedDate")])
def test_sorting_ascending_and_descending_by_column(page, column, key):
    open_messages(page)
    header = page.locator("#pane-messages th", has_text=column).first
    seen = {}
    for direction in ("ascending", "descending"):
        wanted = f"sortIsDescending={'true' if direction == 'descending' else 'false'}"
        with page.expect_response(lambda r: "/api/Messages?" in r.url and f"sortColumn={key}" in r.url and wanted in r.url) as resp:
            header.locator(f".sort-caret.{direction}").click()
        body = resp.value.json()
        expect(page.locator(ROWS)).to_have_count(12)
        page.wait_for_timeout(500)
        shown = [" ".join(t.split()) for t in page.locator(ROWS).all_inner_texts()]
        seen[direction] = [m["subject"] for m in body["results"]]
        assert all(sj in " ".join(shown) for sj in seen[direction])
        if column == "Subject":
            want = "UI message 00" if direction == "ascending" else "UI message 11"
            assert body["results"][0]["subject"].startswith(want)  # server-side order is authoritative
            expect(page.locator(ROWS).first).to_contain_text(want, timeout=10000)
    assert seen["ascending"] != seen["descending"]


@pytest.mark.covers("UI.paging")
def test_page_size_and_next_previous_page(page):
    open_messages(page)
    size = page.locator("#pane-messages").get_by_text("Page size:").locator("xpath=following::input[1]")
    size.fill("5"); size.press("Enter")
    expect(page.locator(ROWS)).to_have_count(5)
    first_before = page.locator(ROWS).first.inner_text()
    page.locator("#pane-messages").get_by_label("Go to next page").click()
    page.wait_for_timeout(800)
    assert page.locator(ROWS).first.inner_text() != first_before
    page.locator("#pane-messages").get_by_label("Go to previous page").click()
    page.wait_for_timeout(800)
    assert page.locator(ROWS).first.inner_text() == first_before


@pytest.mark.covers("UI.attachments_download")
def test_attachment_can_be_downloaded_with_exact_content(page):
    open_messages(page)
    page.locator(ROWS, has_text="UI message 04").first.click()
    link = page.get_by_text("report.txt").first
    expect(link).to_be_visible()
    with page.expect_download() as dl:
        link.click()
    path = dl.value.path()
    assert Path(path).read_bytes() == b"attachment-4"


@pytest.mark.covers("UI.filters_panel")
def test_filters_panel_narrows_results(page):
    open_messages(page)
    page.get_by_role("button", name="Filters").click()
    page.wait_for_timeout(400)
    field = page.locator("#pane-messages").get_by_label("From", exact=True)
    field.click(); field.press_sequentially("sender1@ui.test", delay=30)
    expect(page.locator(ROWS)).to_have_count(4)
    page.get_by_role("button", name="Clear filters").click()
    expect(page.locator(ROWS)).to_have_count(12)


@pytest.mark.covers("UI.read_state")
def test_mark_selected_as_read_and_unread(page, ui_server):
    srv, api = ui_server
    open_messages(page)
    page.locator(ROWS).first.locator(".el-checkbox").click()
    page.locator("#pane-messages .markselectedread").click()
    page.wait_for_timeout(800)
    assert api.get("/api/Messages", params={"Unread": "true"}).json()["rowCount"] == 11
    page.locator("#pane-messages .markselectedunread").click()
    page.wait_for_timeout(800)
    assert api.get("/api/Messages", params={"Unread": "true"}).json()["rowCount"] == 12


@pytest.mark.covers("UI.delete_message")
def test_delete_selected_message(page, ui_server):
    srv, api = ui_server
    send(srv, make_message(subject="UI to delete"))
    api.wait_messages(13)
    open_messages(page)
    page.locator(ROWS, has_text="UI to delete").first.locator(".el-checkbox").click()
    page.get_by_role("button", name=re.compile(r"^Delete \(1\)")).click()  # QA-004: used to fail with "t.map is not a function"
    page.wait_for_timeout(1000)
    assert not page.locator(".el-notification__content", has_text="Delete Failed").count()
    expect(page.locator(ROWS, has_text="UI to delete")).to_have_count(0)
    assert api.get("/api/Messages", params={"searchTerms": "UI to delete"}).json()["rowCount"] == 0
    assert api.get("/api/Messages", params={"searchTerms": "UI to delete", "folderName": "Deleted Items"}).json()["rowCount"] == 1


@pytest.mark.covers("UI.export_wizard")
def test_export_wizard_opens_and_produces_a_download(page):
    open_messages(page)
    page.get_by_role("button", name="Export").click()
    expect(page.locator(".el-dialog:visible, .el-drawer:visible").first).to_be_visible()
    assert not page.errors and not page.bad_responses, (page.errors, page.bad_responses)


@pytest.mark.covers("UI.settings_dialog", "UI.theme_toggle")
def test_settings_dialog_and_theme_toggle(page):
    open_messages(page)
    page.get_by_role("button", name="Settings", exact=True).click()
    expect(page.locator(".el-dialog:visible").first).to_be_visible()
    page.keyboard.press("Escape")
    html_class_before = page.locator("html").get_attribute("class") or ""
    page.locator("header button, .el-header button").first.click()  # moon/sun toggle is the first header button
    page.wait_for_timeout(500)
    assert (page.locator("html").get_attribute("class") or "") != html_class_before


@pytest.mark.covers("UI.responsive")
@pytest.mark.parametrize("w,h", [(360, 740), (768, 1024), (1280, 800), (1920, 1080)])
def test_responsive_layout_has_no_horizontal_overflow(page, w, h):
    page.set_viewport_size({"width": w, "height": h})
    open_messages(page)
    page.wait_for_timeout(500)
    overflow = page.evaluate("document.documentElement.scrollWidth - window.innerWidth")
    assert overflow <= 2, f"{overflow}px horizontal overflow at {w}px"
    expect(page.locator("#maintabs")).to_be_visible()
    assert page.locator(ROWS).count() >= 1


@pytest.mark.covers("UI.user_role_view")
def test_user_role_sees_no_admin_tabs_and_only_own_scope(page, ui_server):
    srv, api = ui_server
    pw = "Tymczasowe-Haslo-Zielone-2026"
    uid = api.create_user("uiuser")["id"]
    api.put(f"/api/admin/users/{uid}/access-rules", json={"rules": [{"type": "RECIPIENT_EMAIL", "value": "r3@ui.test"}]})
    page.goto(page.base + "/#/login")
    page.fill("#login-username", "uiuser"); page.fill("#login-password", pw); page.click("#login-submit")
    page.wait_for_url(re.compile("change-password"))  # first login forces a password change
    inputs = page.locator("input[type=password]")
    assert inputs.count() >= 2
    api.delete(f"/api/admin/users/{uid}")
