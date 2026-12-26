"""Panel forms driven in a real browser, then checked through the API.

Why: the API tests send JSON directly, so a form that builds a wrong request (the relay-rules form in 1.0.22 dropped the
`expression` field) stays invisible. Every test here types into the real form, saves, and reads the result back through the
API independently of the panel. One test per form: user groups, Entra tenants, compose and send, mail folders and mail rules,
import and share, export wizard to a downloaded file, and the read-only screens (server log, sessions, audit, API browser).
"""
import io
import os
import re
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
USER_PASSWORD = "Tymczasowe-Haslo-Zielone-2026"


@pytest.fixture(scope="module")
def env():
    sink = SmtpSink()
    s = Server(env={"RelayOptions__Enabled": "true"}).start()
    admin = s.admin()
    yield s, admin, sink
    sink.close()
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
def page(browser, env, request):
    s, _, _ = env
    ctx = browser.new_context(viewport={"width": 1400, "height": 900}, accept_downloads=True)
    pg = ctx.new_page()
    pg.errors = []
    pg.on("pageerror", lambda e: pg.errors.append(str(e)))
    failed = []
    pg.on("requestfailed", lambda r: failed.append(f"{r.method} {r.url}: {r.failure}"))
    pg.base = s.base
    yield pg
    if getattr(request.node, "rep_call", None) is not None and request.node.rep_call.failed:
        # in the log as well, so that a failure can be read without the screenshot
        print("page errors:", pg.errors, "\nfailed requests:", failed, "\ndialogs:", pg.locator(".el-dialog:visible").all_inner_texts())
        pg.screenshot(path=str(SHOTS / (re.sub(r"\W+", "_", request.node.name) + ".png")), full_page=True)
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


def wait(cond, what, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        if cond():
            return
        time.sleep(0.1)
    raise AssertionError(what)


def confirm_box(pg):
    """Accept an Element Plus confirmation (delete, 'External relay is ON ...')."""
    pg.locator(".el-message-box__btns .el-button--primary").click()


def tick(pg, element_id, state=True):
    """Element Plus hides the real checkbox input; click its label until it is in the wanted state."""
    box = pg.locator(f"label.el-checkbox:has(#{element_id})")
    if box.locator("input").is_checked() != state:
        box.click()
    assert box.locator("input").is_checked() == state


def new_user(admin, name, **flags):
    user = admin.create_user(name, **flags)
    r = admin.put(f"/api/admin/users/{user['id']}", json={"mustChangePassword": False})
    assert r.status_code == 200, r.text
    return user


# ---- user groups ---------------------------------------------------------------------------------------------------
@pytest.mark.covers("UI.user_groups_form", "POST /api/admin/user-groups", "PUT /api/admin/user-groups/{id}", "DELETE /api/admin/user-groups/{id}")
def test_user_group_created_edited_and_deleted_in_the_form(page, env):
    s, admin, _ = env
    member = new_user(admin, "grpmember")
    login(page)
    page.goto(s.base + "/#/user-groups")
    page.click("#usergroups-new")

    # Validation: the server refuses an empty name and the form shows why instead of closing.
    page.click("#ug-submit")
    expect(page.locator(".ug-error").first).to_be_visible()
    assert admin.get("/api/admin/user-groups").json() == []

    page.fill("#ug-name", "Support team")
    page.fill("#ug-description", "first line support")
    tick(page, "ug-canread")
    page.locator(".el-select:has(#ug-members)").click()
    page.locator(".el-select-dropdown__item", has_text="grpmember").click()
    page.keyboard.press("Escape")
    page.click("#ug-submit")
    expect(page.locator("#usergroups-table")).to_contain_text("Support team")

    groups = admin.get("/api/admin/user-groups").json()
    assert len(groups) == 1, groups
    g = groups[0]
    assert g["name"] == "Support team" and g["description"] == "first line support"
    assert g["canMarkMessagesRead"] is True and g["canDeleteMessages"] is False and g["canViewAllRecipients"] is False
    assert [m if isinstance(m, str) else m.get("id") for m in g["members"]] == [member["id"]] or len(g["members"]) == 1
    expect(page.locator("#usergroups-table")).to_contain_text("Mark read")

    # Edit: another permission, group disabled.
    page.click(".ug-edit")
    expect(page.locator("#ug-name")).to_have_value("Support team")
    tick(page, "ug-candelete")
    tick(page, "ug-enabled", False)
    page.click("#ug-submit")
    expect(page.locator("#usergroups-table")).to_contain_text("Disabled")
    g = admin.get("/api/admin/user-groups").json()[0]
    assert g["canDeleteMessages"] is True and g["isEnabled"] is False

    # Delete.
    page.click(".ug-delete")
    confirm_box(page)
    wait(lambda: admin.get("/api/admin/user-groups").json() == [], "the group is deleted")
    assert not page.errors, page.errors


# ---- Microsoft Entra ID settings (no real tenant: only the form, the validation and what is stored) ----------------------
@pytest.mark.covers("UI.entra_form", "GET /api/admin/entra/tenants", "POST /api/admin/entra/tenants", "DELETE /api/admin/entra/tenants/{id}")
def test_entra_tenant_form_validates_saves_and_deletes(page, env):
    s, admin, _ = env
    login(page)
    page.goto(s.base + "/#/entra")
    expect(page.locator("#entra-tenants")).to_contain_text("No Entra ID tenant is configured yet")
    page.click("#entra-tenant-add")
    page.fill("#entra-name", "Contoso")
    page.fill("#entra-tenant", "not-a-guid")
    page.fill("#entra-client", "also-not-a-guid")
    page.click("#entra-save")
    expect(page.locator(".el-dialog__body .entra-alert").first).to_be_visible()   # the dialog stays open and says why
    assert admin.get("/api/admin/entra/tenants").json() == []

    page.fill("#entra-tenant", "11111111-2222-3333-4444-555555555555")
    page.fill("#entra-client", "66666666-7777-8888-9999-000000000000")
    page.click("#entra-save")
    expect(page.locator("#entra-tenants")).to_contain_text("Contoso")
    tenants = admin.get("/api/admin/entra/tenants").json()
    assert len(tenants) == 1 and tenants[0]["tenantId"] == "11111111-2222-3333-4444-555555555555"
    assert tenants[0]["clientId"] == "66666666-7777-8888-9999-000000000000" and tenants[0]["name"] == "Contoso"
    # The panel says that the redirect address is missing (http on an IP address is not one that Azure accepts, so none was filled in).
    assert not tenants[0]["redirectUri"]
    expect(page.locator("#entra-redirect-missing")).to_contain_text("Contoso")
    page.click(".entra-tenant-edit")
    page.fill("#entra-redirect", "https://mail.example/api/account/entra/callback")
    page.click("#entra-save")
    expect(page.locator("#entra-redirect-missing")).to_have_count(0)
    tenants = admin.get("/api/admin/entra/tenants").json()
    assert tenants[0]["redirectUri"] == "https://mail.example/api/account/entra/callback"
    assert "clientSecret" not in tenants[0] or not tenants[0].get("clientSecret")   # secrets never come back

    # The "password sign-in" switch is a form control too: switching it off is stored, switching it on again restores it.
    page.locator(".el-switch:has(#entra-local)").click()
    wait(lambda: admin.get("/api/admin/entra/settings").json()["localLoginEnabled"] is False, "password sign-in switched off")
    page.locator(".el-switch:has(#entra-local)").click()
    wait(lambda: admin.get("/api/admin/entra/settings").json()["localLoginEnabled"] is True, "password sign-in switched on")

    page.click(".entra-tenant-delete")
    confirm_box(page)
    wait(lambda: admin.get("/api/admin/entra/tenants").json() == [], "tenant deleted")
    assert not page.errors, page.errors


@pytest.mark.covers("UI.entra_setup", "POST /api/admin/entra/tenants")
def test_entra_setup_by_command_saves_the_tenant(page, env):
    s, admin, _ = env
    tenant, client = "11111111-2222-3333-4444-555555555556", "66666666-7777-8888-9999-000000000001"
    login(page)
    page.route("**/api/admin/entra/setup", lambda r: r.fulfill(json={"codeSignInAvailable": False, "redirectUri": None}))
    page.goto(s.base + "/#/entra")
    page.click("#entra-setup-open")
    expect(page.locator("#entra-setup-start")).to_have_count(0)
    page.fill("#entra-setup-redirect", "http://mail.example/api/account/entra/callback")
    expect(page.locator("#entra-setup-command")).to_have_value("")          # Microsoft accepts http only for localhost
    page.fill("#entra-setup-redirect", "https://mail.example/api/account/entra/callback")
    expect(page.locator("#entra-setup-command")).to_have_value(re.compile(r"^ID=\$\(az ad app create .*mail\.example"))
    page.fill("#entra-setup-name", "Contoso setup")
    page.fill("#entra-setup-result", "ERROR: Insufficient privileges")
    expect(page.locator("#entra-setup-save")).to_be_disabled()
    page.fill("#entra-setup-result", f"tenant={tenant} client={client}")
    page.screenshot(path=str(SHOTS / "entra-setup-command.png"))
    page.click("#entra-setup-save")
    expect(page.locator("#entra-setup-consent")).to_have_attribute("href", re.compile(f"/{tenant}/adminconsent\\?client_id={client}&"))
    saved = admin.get("/api/admin/entra/tenants").json()
    assert [(t["tenantId"], t["clientId"], t["redirectUri"], t["isEnabled"]) for t in saved] == \
        [(tenant, client, "https://mail.example/api/account/entra/callback", True)]
    page.click("#entra-setup-close")
    expect(page.locator("#entra-tenants")).to_contain_text("Contoso setup")
    assert admin.delete(f"/api/admin/entra/tenants/{saved[0]['id']}").status_code == 204


@pytest.mark.covers("UI.entra_setup")
def test_entra_setup_by_code_waits_and_shows_the_result(page, env):
    """The answers of the server are replaced: a real run needs a tenant. The server side is in the xUnit tests EntraSetupTests."""
    s, _, _ = env
    polls = []

    def progress(route):
        polls.append(route.request.url)
        if len(polls) == 1:
            route.fulfill(json={"completed": False, "tenant": None, "consentUrl": None})
        elif len(polls) == 2:
            route.fulfill(status=400, json={"errors": ["The code has expired. Start again."]})
        else:
            route.fulfill(json={"completed": True, "tenant": {"id": "x", "name": "contoso.example"}, "consentUrl": "https://login.microsoftonline.com/t/adminconsent"})

    def setup(route):
        if route.request.method == "GET":
            route.fulfill(json={"codeSignInAvailable": True, "redirectUri": "https://mail.example/api/account/entra/callback"})
        else:
            route.fulfill(json={"id": "11111111-1111-1111-1111-111111111111", "userCode": "ABCD1234", "verificationUri": "https://microsoft.com/devicelogin",
                                "expiresIn": 900, "interval": 1})

    login(page)
    page.route("**/api/admin/entra/setup", setup)
    page.route("**/api/admin/entra/setup/*/progress", progress)
    page.goto(s.base + "/#/entra")
    page.click("#entra-setup-open")
    expect(page.locator("#entra-setup-command")).to_have_count(0)
    expect(page.locator("#entra-setup-description")).to_contain_text("Huherko FakeSMTP (mail.example)")
    page.wait_for_timeout(500)
    page.screenshot(path=str(SHOTS / "entra-setup-start.png"))
    page.click("#entra-setup-start")
    expect(page.locator("#entra-setup-code")).to_have_text("ABCD1234")
    expect(page.locator("#entra-setup-page")).to_have_attribute("href", "https://microsoft.com/devicelogin")
    page.screenshot(path=str(SHOTS / "entra-setup-code.png"))
    expect(page.locator("#entra-setup")).to_contain_text("The code has expired")   # and the command is offered
    expect(page.locator("#entra-setup-command")).to_be_visible()
    page.click("#entra-setup-start")
    expect(page.locator("#entra-setup-consent")).to_be_visible()
    page.screenshot(path=str(SHOTS / "entra-setup-done.png"))
    assert len(polls) == 3


# ---- compose and send ------------------------------------------------------------------------------------------------
@pytest.mark.covers("UI.compose_send", "POST /api/Messages/send")
def test_compose_dialog_sends_through_a_relay_rule(page, env):
    s, admin, sink = env
    sink.messages.clear()
    put = admin.put("/api/admin/relay-rules", json={"rules": [
        {"name": "ui compose", "action": "FORWARD", "scope": "MANUAL", "targetHost": "127.0.0.1", "targetPort": sink.port,
         "targetTlsMode": "None", "expression": "SENDER_DOMAIN = ui.test"}]})
    assert put.status_code == 200, put.text
    admin.delete_all_messages()
    send(s, make_message(sender="seed@ui.test", to=("seed@host.test",), subject="seed for the toolbar"))   # the toolbar needs a mailbox
    admin.wait_messages(1)
    login(page)
    page.get_by_role("button", name="Compose").click()
    dlg = page.locator(".el-dialog", has_text="Send")
    expect(dlg).to_be_visible()
    from_input = dlg.locator(".el-form-item", has_text="From").locator("input").first
    from_input.fill("composer@ui.test")
    dlg.locator(".el-form-item", has_text="To").locator("input").first.fill("dest@ext.test")
    dlg.locator(".el-form-item", has_text="Subject").locator("input").first.fill("typed in the compose dialog")
    dlg.locator(".ql-editor").click()
    page.keyboard.type("hello from the compose form zażółć")
    dlg.get_by_role("button", name="Send").click()
    wait(lambda: len(sink.messages) == 1, "the composed message reached the upstream server")
    m = sink.messages[0]
    assert m["from"] == "composer@ui.test" and m["to"] == ["dest@ext.test"]
    assert b"Subject: typed in the compose dialog" in m["data"]
    assert "hello from the compose form" in m["data"].decode("utf-8", "replace") or b"hello from the compose form" in m["data"]
    expect(page.locator(".el-notification", has_text="Message sent")).to_be_visible()
    # A sender outside the rule is refused and the dialog reports it (nothing leaves).
    page.get_by_role("button", name="Compose").click()
    dlg = page.locator(".el-dialog", has_text="Send")
    dlg.locator(".el-form-item", has_text="From").locator("input").first.fill("someone@blocked.test")
    dlg.locator(".el-form-item", has_text="To").locator("input").first.fill("dest@ext.test")
    dlg.locator(".el-form-item", has_text="Subject").locator("input").first.fill("must not leave")
    dlg.get_by_role("button", name="Send").click()
    expect(page.locator(".el-notification", has_text="Send Failed")).to_be_visible()
    time.sleep(1)
    assert len(sink.messages) == 1
    admin.put("/api/admin/relay-rules", json={"rules": []})
    assert not page.errors, page.errors


# ---- folders and mail rules of an ordinary user -------------------------------------------------------------------------
@pytest.mark.covers("UI.mail_folders", "UI.mail_rules")
def test_user_creates_folder_and_rule_in_the_panel_and_the_rule_files_new_mail(page, env):
    s, admin, _ = env
    admin.delete_all_messages()
    uid = new_user(admin, "ruleuser")["id"]
    admin.put(f"/api/admin/users/{uid}/access-rules", json={"rules": [{"type": "RECIPIENT_EMAIL", "value": "ruleuser@ui.test"}]})
    send(s, make_message(sender="billing@ext.test", to=("ruleuser@ui.test",), subject="Your invoice 42", text="pay"))
    send(s, make_message(sender="news@ext.test", to=("ruleuser@ui.test",), subject="Newsletter", text="read"))
    login(page, "ruleuser", USER_PASSWORD)
    expect(page.locator("#pane-messages .el-table__row").first).to_be_visible()   # the mailbox is selected, so folders can load

    # Folder through the dialog.
    page.get_by_role("button", name="Folders").click()
    page.locator(".add-root").click()
    page.locator(".el-message-box__input input").fill("Invoices")
    page.locator(".el-message-box__btns .el-button--primary").click()
    expect(page.locator(".el-dialog", has_text="Mail folders")).to_contain_text("Invoices")
    from harness import Api
    api = Api.login(s, "ruleuser", USER_PASSWORD)
    me = api.get("/api/mail/folders")
    assert me.ok and any(f["name"] == "Invoices" for f in me.json()), me.text
    page.keyboard.press("Escape")

    # Rule through the dialog: Subject contains "invoice" -> move to Invoices.
    expect(page.locator(".mailrulesbutton")).to_be_visible(timeout=15000)   # appears once the user owns a folder
    page.locator(".mailrulesbutton").click()
    dlg = page.locator(".el-dialog", has_text="Mail rules")
    dlg.locator(".new-rule").click()
    dlg.locator("input[name=ruleName]").fill("Invoices to folder")
    dlg.locator(".row").nth(0).locator(".el-select").first.click()
    page.locator(".el-select-dropdown__item:visible", has_text=re.compile("^Subject$")).click()
    dlg.locator(".row").nth(0).locator("input[placeholder=value]").fill("invoice")
    dlg.locator(".row").nth(1).locator(".el-select").nth(1).click()
    page.locator(".el-select-dropdown__item", has_text="Invoices").last.click()
    dlg.get_by_role("button", name="Save").click()
    expect(dlg.locator(".rules-table")).to_contain_text("Invoices to folder")
    rules = api.get("/api/mail/rules")
    assert rules.ok and [r["name"] for r in rules.json()] == ["Invoices to folder"], rules.text
    stored = rules.json()[0]
    assert stored["conditions"][0]["field"] == "Subject" and stored["conditions"][0]["value"] == "invoice", stored
    assert stored["actions"][0]["type"] == "MoveToFolder" and stored["actions"][0]["folder"] == "Invoices", stored
    page.keyboard.press("Escape")

    # "Run on existing messages" files the invoice that is already there ...
    page.locator(".mailrulesbutton").click()
    dlg = page.locator(".el-dialog", has_text="Mail rules")
    dlg.locator("button[title='Run on existing messages']").click()
    confirm_box(page)
    wait(lambda: [m["subject"] for m in api.messages(folderName="Invoices")["results"]] == ["Your invoice 42"], "the rule moved the existing invoice")
    page.keyboard.press("Escape")
    # ... and the same rule files a new message on delivery; the newsletter stays in the inbox.
    send(s, make_message(sender="billing@ext.test", to=("ruleuser@ui.test",), subject="Second invoice 43", text="pay again"))
    wait(lambda: len(api.messages(folderName="Invoices")["results"]) == 2, "the rule filed the new message on delivery")
    inbox = api.messages(folderName="Inbox")["results"]
    assert [m["subject"] for m in inbox] == ["Newsletter"], inbox
    assert not page.errors, page.errors


# ---- import and share --------------------------------------------------------------------------------------------------
@pytest.mark.covers("UI.import_share", "POST /api/messages/import")
def test_admin_imports_an_eml_in_the_dialog_and_shares_it_with_a_user(page, env, tmp_path):
    s, admin, _ = env
    admin.delete_all_messages()
    new_user(admin, "shareuser")
    eml = tmp_path / "shared.eml"
    eml.write_bytes(b"From: boss@ui.test\r\nTo: team@ui.test\r\nSubject: imported through the dialog\r\nDate: Wed, 01 Jan 2025 12:00:00 +0000\r\n"
                    b"Content-Type: text/plain; charset=utf-8\r\n\r\nimported body\r\n")
    login(page)
    page.locator(".importmessagesbutton").click()
    dlg = page.locator(".el-dialog", has_text="Import messages")
    dlg.locator("input[type=file]").set_input_files(str(eml))
    dlg.locator(".el-form-item", has_text="Also give access to users").locator(".el-select").click()
    page.locator(".el-select-dropdown__item", has_text="shareuser").click()
    page.keyboard.press("Escape")
    dlg.get_by_role("button", name="Import", exact=True).click()
    wait(lambda: any(m["subject"] == "imported through the dialog" for m in admin.messages()["results"]), "the message was imported")
    shares = admin.get("/api/messages/import/targets")
    assert shares.status_code == 200
    # shareuser sees the message because the import form granted access.
    from harness import Api
    ruser = Api.login(s, "shareuser", USER_PASSWORD)
    wait(lambda: any(m["subject"] == "imported through the dialog" for m in ruser.messages()["results"]), "the shared message is visible to the user")
    assert not page.errors, page.errors


@pytest.mark.covers("UI.import_share")
@pytest.mark.parametrize("width", [1000, 1200, 1300, 1400])
def test_page_header_does_not_push_the_toolbar_while_live_updates_connect(page, env, width):
    """The header used to wrap to a second line while "Connecting..." was shown next to the server state; when the connection
    was ready, the whole page moved up. A mouse press on Import was then released over another button and nothing happened."""
    page.set_viewport_size({"width": width, "height": 900})
    held = []
    page.route("**/hubs/notifications/negotiate*", held.append)
    login(page)
    connecting = page.locator(".el-header").get_by_role("button", name="Connecting...")
    expect(connecting).to_be_visible()
    expect(page.locator(".el-header")).to_contain_text("SMTP server listening on port")
    expect(page.locator(".el-header")).to_contain_text("Version: ")
    page.wait_for_function("/Version: \\S/.test(document.querySelector('.el-header').innerText)")
    button = page.locator(".importmessagesbutton")
    before = button.bounding_box()
    page.mouse.move(before["x"] + before["width"] / 2, before["y"] + before["height"] / 2)
    page.mouse.down()
    wait(lambda: held, "the live connection was requested")
    held.pop().continue_()
    expect(connecting).to_be_hidden()
    assert button.bounding_box() == before
    page.mouse.up()
    expect(page.locator(".el-dialog", has_text="Import messages")).to_be_visible()
    assert not page.errors, page.errors


# ---- export wizard: every step, then the downloaded file ------------------------------------------------------------------
@pytest.mark.covers("UI.export_wizard_download", "EXPORT.csv", "EXPORT.xlsx")
@pytest.mark.parametrize("fmt", ["CSV", "XLSX"])
def test_export_wizard_runs_to_a_downloaded_file_with_the_messages(page, env, fmt):
    s, admin, _ = env
    admin.delete_all_messages()
    for i in range(3):
        send(s, make_message(sender=f"exp{i}@ui.test", to=("box@ui.test",), subject=f"wizard export {i}", text="body"))
    admin.wait_messages(3)
    login(page)
    expect(page.locator("#pane-messages .el-table__row").first).to_be_visible()
    page.locator(".exportmessagesbutton").click()
    dlg = page.locator(".el-dialog", has_text="Export messages")
    dlg.locator("#export-format").get_by_text(fmt, exact=True).click()
    dlg.get_by_role("button", name="Next").click()
    dlg.locator("#export-scope").get_by_text("All messages available to me").click()
    dlg.get_by_role("button", name="Next").click()      # fields
    dlg.get_by_role("button", name="Next").click()      # options
    dlg.get_by_role("button", name="Next").click()      # summary
    expect(dlg.locator("#export-summary")).to_contain_text(fmt)
    dlg.locator("#export-start").click()
    expect(dlg.locator("#export-download")).to_be_visible(timeout=30000)
    with page.expect_download() as d:
        dlg.locator("#export-download").click()
    path = d.value.path()
    data = Path(path).read_bytes()
    assert d.value.suggested_filename.lower().endswith(fmt.lower()), d.value.suggested_filename
    if fmt == "CSV":
        text = data.decode("utf-8-sig")
        assert all(f"wizard export {i}" in text for i in range(3)), text[:300]
    else:
        assert data[:2] == b"PK"
        from openpyxl import load_workbook
        ws = load_workbook(io.BytesIO(data)).active
        cells = " ".join(str(c.value) for row in ws.iter_rows() for c in row if c.value)
        assert all(f"wizard export {i}" in cells for i in range(3)), cells[:300]
    assert not page.errors, page.errors


# ---- read-only screens must show real data, not just render --------------------------------------------------------------
@pytest.mark.covers("UI.log_screens")
def test_server_log_sessions_audit_and_api_browser_show_data(page, env):
    s, admin, _ = env
    admin.delete_all_messages()
    send(s, make_message(sender="screen@ui.test", to=("box@ui.test",), subject="for the sessions screen"))
    admin.wait_messages(1)
    login(page)
    page.goto(s.base + "/#/serverlog")
    expect(page.locator(".serverlog")).to_contain_text(re.compile("listening|Starting|Started", re.I))
    page.goto(s.base + "/#/sessions")
    expect(page.locator(".el-table__row:visible").first).to_be_visible()
    page.goto(s.base + "/#/audit")
    expect(page.locator(".el-table__row:visible").first).to_be_visible()
    page.goto(s.base + "/#/api-browser")
    expect(page.get_by_text("/api/Messages").first).to_be_visible()
    assert not page.errors, page.errors


# ---- reply quote and expression editor (stage 11) ----------------------------------------------------------------------
@pytest.mark.covers("UI.reply_quote")
def test_reply_quotes_the_sender_as_text_and_ignores_markup_in_the_from_header(page, env):
    """S11-016: the From header was put into the reply as HTML, so `<address>` disappeared and markup in it was rendered."""
    s, admin, sink = env
    put = admin.put("/api/admin/relay-rules", json={"rules": [
        {"name": "ui reply", "action": "FORWARD", "scope": "MANUAL", "targetHost": "127.0.0.1", "targetPort": sink.port,
         "targetTlsMode": "None", "expression": "SENDER_DOMAIN = host.test"}]})
    assert put.status_code == 200, put.text
    try:
        admin.delete_all_messages()
        raw = (b'From: "Mallory <img src=https://tracker.example.test/pixel.png>" <mallory@ext.test>\r\n'
               b"To: me@host.test\r\nSubject: quote me\r\n\r\nplain <b>text</b> body\r\n")
        with s.smtp() as c:
            c.sendmail("mallory@ext.test", ["me@host.test"], raw)
        admin.wait_messages(1)
        remote = []
        page.on("request", lambda r: remote.append(r.url) if "tracker.example.test" in r.url else None)
        login(page)
        page.locator("#pane-messages .el-table__row").first.click()
        page.get_by_role("button", name="Reply", exact=True).first.click()
        editor = page.locator(".el-dialog .ql-editor")
        expect(editor).to_contain_text("wrote:")
        expect(editor).to_contain_text("<mallory@ext.test>")
        expect(editor).to_contain_text("plain <b>text</b> body")
        assert editor.locator("img").count() == 0
        assert not remote, remote
        assert not page.errors, page.errors
    finally:
        admin.put("/api/admin/relay-rules", json={"rules": []})


@pytest.mark.covers("UI.reply_quote")
def test_reply_to_a_message_without_sender_and_body_has_no_placeholder_text(page, env):
    """Missing headers must not become the words "undefined" or "null" in a reply somebody sends."""
    s, admin, sink = env
    put = admin.put("/api/admin/relay-rules", json={"rules": [
        {"name": "ui reply", "action": "FORWARD", "scope": "MANUAL", "targetHost": "127.0.0.1", "targetPort": sink.port,
         "targetTlsMode": "None", "expression": "SENDER_DOMAIN = host.test"}]})
    assert put.status_code == 200, put.text
    try:
        admin.delete_all_messages()
        with s.smtp() as c:
            c.sendmail("bounce@ext.test", ["me@host.test"], b"To: me@host.test\r\n\r\n")
        admin.wait_messages(1)
        login(page)
        page.locator("#pane-messages .el-table__row").first.click()
        page.get_by_role("button", name="Reply", exact=True).first.click()
        editor = page.locator(".el-dialog .ql-editor")
        expect(editor).to_be_visible()
        text = editor.inner_text() + " ".join(page.locator(".el-dialog input").evaluate_all("e => e.map(x => x.value)"))
        assert not re.search(r"undefined|null|NaN|\[object", text), text
        assert not page.errors, page.errors
    finally:
        admin.put("/api/admin/relay-rules", json={"rules": []})


@pytest.mark.covers("UI.expression_editor")
def test_expression_editor_checks_the_syntax_under_the_content_security_policy(page, env):
    """S11-017: the check used `new Function`, which the enforced policy refuses, so every expression was "invalid"."""
    login(page)
    page.get_by_role("button", name="Settings", exact=True).click()
    settings = page.locator(".el-dialog:visible").first
    settings.locator(".settings-nav-item", has_text="SMTP").first.click()
    settings.locator(".el-form-item", has_text="Recipient validation expression").get_by_role("button", name="Edit").click()
    dlg = page.locator(".expression-editor-dialog:visible, .el-dialog:has(.expression-editor)").last
    for text, valid in (('recipient.endsWith("@example.com")', True), ("recipient.endsWith(", False), ("a) + (b", False)):
        # Set as a whole: while typing, the editor would close the brackets by itself.
        page.evaluate("t => document.querySelector('.expression-editor .ace_editor').env.editor.setValue(t, 1)", text)
        dlg.get_by_role("button", name="Validate").click()
        expect(dlg.locator(".validation-result")).to_contain_text("syntax is valid" if valid else "Syntax error")
    assert not page.errors, page.errors


def test_settings_open_after_the_server_state_could_not_be_loaded(page, env):
    """The failed answer was kept: Settings showed "Network Error" without any form until the page was reloaded."""
    state = {"offline": True, "refused": 0}

    def server_state(route):
        if state["offline"] and route.request.method == "GET":
            state["refused"] += 1
            return route.abort()
        route.continue_()

    page.route("**/api/Server", server_state)
    login(page)
    deadline = time.time() + 15
    while state["refused"] < 2 and time.time() < deadline:  # when the page opens and again when the live connection is ready
        page.wait_for_timeout(100)
    assert state["refused"] >= 2
    page.wait_for_timeout(300)
    state["offline"] = False
    page.get_by_role("button", name="Settings", exact=True).click()
    expect(page.locator(".el-dialog:visible .settings-nav-item").first).to_be_visible()


# ---- log files (ADR-093) -------------------------------------------------------------------------------------------------
def pick(pg, select, text):
    pg.locator(f".el-select:has({select})").click()
    pg.locator(".el-select-dropdown__item:visible", has_text=text).first.click()


@pytest.mark.covers("UI.file_logs_form")
def test_log_files_tab_saves_and_diagnostics_shows_the_state(page, env):
    s, admin, _ = env
    login(page)
    page.get_by_role("button", name="Settings", exact=True).click()
    dialog = page.locator(".el-dialog:visible")
    dialog.locator(".settings-nav-item", has_text="Log files").click()
    expect(dialog.locator("#file-log-directory")).to_have_value(re.compile("logs$"))
    expect(dialog.locator("#file-log-directory")).to_have_attribute("readonly", "")
    dialog.locator(".el-switch:has(#file-log-enabled)").click()
    pick(page, "#file-log-format", "ECS")
    for field, value in (("#file-log-days", "14"), ("#file-log-file-mb", "20"), ("#file-log-total-mb", "200")):
        box = dialog.locator(f".el-input-number{field} input, input{field}").first
        box.fill(value)
        box.press("Tab")
    page.screenshot(path=str(SHOTS / "log_files_tab.png"))
    dialog.locator("#settings-save").click()
    wait(lambda: admin.get("/api/Server").json()["fileLogEnabled"], "log files were not switched on")
    saved = admin.get("/api/Server").json()
    assert (saved["fileLogFormat"], saved["fileLogRetentionDays"], saved["fileLogMaxFileSizeMb"], saved["fileLogMaxTotalSizeMb"]) == ("Ecs", 14, 20, 200)
    wait(lambda: (s.dir / "data" / "logs" / "fakesmtp-audit.ecs.ndjson").exists(), "no log file")

    page.goto(page.base + "/#/diagnostics")
    expect(page.locator("#diagnostics-filelog")).to_contain_text("on (Ecs)")
    assert admin.post("/api/Server", json={"fileLogEnabled": False}).status_code == 200
    assert not page.errors, page.errors


# ---- encryption of IMAP and POP3 (ADR-099) -------------------------------------------------------------------------------
@pytest.mark.covers("IMAP.secure_required_default", "POP3.secure_required_default")
def test_turning_the_mail_encryption_off_needs_the_acceptance_of_the_risk(page, env):
    s, admin, _ = env

    def modes():
        now = admin.get("/api/Server").json()
        return now["imapTlsMode"], now["pop3SecureConnectionRequired"]
    assert modes() == ("StartTls", True)
    login(page)
    page.get_by_role("button", name="Settings", exact=True).click()
    dialog = page.locator(".el-dialog:visible")
    dialog.locator(".settings-nav-item", has_text="IMAP Server").click()
    dialog.locator(".el-form-item:visible", has_text="TLS mode").locator(".el-select").click()
    page.locator(".el-select-dropdown__item:visible", has_text="None").click()
    dialog.locator(".settings-nav-item", has_text="POP3 Server").click()
    dialog.locator(".el-form-item:visible", has_text="Require Secure Connection").locator(".el-switch").click()

    risk = page.locator(".el-message-box")
    dialog.locator("#settings-save").click()
    expect(risk).to_contain_text("IMAP and POP3 will accept passwords without encryption")
    page.screenshot(path=str(SHOTS / "mail_encryption_risk.png"))
    risk.get_by_role("button", name="Cancel").click()
    expect(risk).to_be_hidden()
    assert modes() == ("StartTls", True), "cancelled: nothing is saved"

    dialog.locator("#settings-save").click()
    risk.get_by_role("button", name="Accept the risk").click()
    wait(lambda: modes() == ("None", False), "the accepted change was not saved")
    assert admin.post("/api/Server", json={"imapTlsMode": "StartTls", "pop3SecureConnectionRequired": True}).status_code == 200
    wait(lambda: modes() == ("StartTls", True), "the encryption was not switched on again")
    assert not page.errors, page.errors
