"""Panel screens with refused input, empty results and boundary values (stage 11), next to the happy paths of test_ui*.py."""
import re

import pytest

from harness import Api, make_message, send
from test_ui_forms import USER_PASSWORD, browser, env, login, new_user, page, pytest_runtest_makereport, wait  # noqa: F401 (fixtures)

pytest.importorskip("playwright.sync_api")
from playwright.sync_api import expect  # noqa: E402

pytestmark = pytest.mark.layer("ui")
ROWS = "#pane-messages .el-table__row"
LONG = "L" * 900


@pytest.fixture()
def odd_mail(env):
    """Three messages whose texts would break a screen that puts them into HTML or into a query without care."""
    s, admin, _ = env
    admin.delete_all_messages()
    send(s, make_message(sender="a@ui.test", to=("x@ui.test",), subject="<img src=x onerror=window.pwned=1>", text="markup",
                         attachments=[("<b>..\\evil & co.txt", b"exact \x00\xff bytes", "application", "octet-stream"), ("empty.bin", b"", "application", "octet-stream")]))
    send(s, make_message(sender="b@ui.test", to=("x@ui.test",), subject=LONG, text="long"))
    send(s, make_message(sender="c@ui.test", to=("x@ui.test",), subject="100% _under_ 'quote'", text="wildcards"))
    admin.wait_messages(3)
    return s, admin


@pytest.mark.covers("UI.message_list", "UI.open_message", "UI.attachments_download")
def test_markup_long_and_odd_texts_are_shown_as_text(page, odd_mail):
    login(page)
    expect(page.locator(ROWS)).to_have_count(3)
    row = page.locator(ROWS, has_text="onerror")
    expect(row).to_contain_text("<img src=x onerror=window.pwned=1>")
    row.click()
    link = page.get_by_text("evil & co.txt").first
    expect(link).to_be_visible()
    with page.expect_download() as d:
        link.click()
    assert open(d.value.path(), "rb").read() == b"exact \x00\xff bytes"
    assert not re.search(r"[\\/]", d.value.suggested_filename), d.value.suggested_filename
    mid = next(m["id"] for m in odd_mail[1].messages()["results"] if "onerror" in m["subject"])
    assert odd_mail[1].get(f"/api/Messages/{mid}/part/no-such-part/content").status_code == 404
    assert page.evaluate("window.pwned") is None
    assert page.evaluate("document.documentElement.scrollWidth - window.innerWidth") <= 2, "a long subject widens the page"
    assert not page.errors, page.errors


@pytest.mark.covers("UI.search", "UI.sort", "UI.paging", "UI.message_list")
def test_search_with_wildcards_no_match_and_too_long_text(page, odd_mail):
    login(page)
    expect(page.locator(ROWS)).to_have_count(3)
    box = page.get_by_placeholder("Search").first
    for text, count in (("100%", 1), ("_under_", 1), ("'quote'", 1), ("%", 1), ("' OR 1=1 --", 0), ("nothing-matches", 0), ("L" * 900, 1)):
        box.fill(text)
        box.press("Enter")
        expect(page.locator(ROWS), f"search {text[:20]!r}").to_have_count(count)
    # Sorting and paging of an empty result change nothing and raise no error.
    box.fill("nothing-matches")
    box.press("Enter")
    expect(page.locator(ROWS)).to_have_count(0)
    page.locator("#pane-messages th", has_text="Subject").first.locator(".sort-caret.ascending").click()
    expect(page.get_by_label("Go to next page").first).to_be_disabled()
    size = page.locator("#pane-messages").get_by_text("Page size:").locator("xpath=following::input[1]")
    for invalid, corrected in (("0", "1"), ("-5", "1"), ("999999999", "1000"), ("30", "30")):   # the server refuses more than 1000
        size.fill(invalid)
        size.press("Enter")
        expect(size).to_have_value(corrected)
    box.fill("")
    box.press("Enter")
    expect(page.locator(ROWS)).to_have_count(3)
    assert not page.errors, page.errors


@pytest.mark.covers("UI.search")
def test_search_works_when_nothing_else_refreshes_the_list(page, odd_mail):
    """S11-019: the search box refreshed only a sample object; results came when new mail or the first load refreshed the list."""
    login(page)
    expect(page.locator(ROWS)).to_have_count(3)
    page.wait_for_timeout(3000)   # the refreshes of the first load are over
    box = page.get_by_placeholder("Search").first
    for text, count in (("wild-no-match", 0), ("100%", 1), ("", 3)):
        box.fill(text)
        expect(page.locator(ROWS), f"search {text!r}").to_have_count(count)
    page.get_by_role("button", name="Filters").click()
    page.locator(".advancedsearch .el-form-item", has_text="From").first.locator("input").first.fill("b@ui.test")
    expect(page.locator(ROWS)).to_have_count(1)
    assert not page.errors, page.errors


@pytest.mark.covers("UI.live_updates")
def test_reconnect_button_restores_live_updates(page, odd_mail):
    """S11-019: the button had its own "this" and did nothing."""
    s, admin = odd_mail
    login(page)
    expect(page.locator(ROWS)).to_have_count(3)
    button = page.get_by_role("button", name="Auto refresh disabled")
    s.stop()
    expect(button.first).to_be_visible(timeout=20000)
    s.start()
    button.first.click()
    expect(button).to_have_count(0, timeout=20000)
    send(s, make_message(sender="d@ui.test", to=("x@ui.test",), subject="after reconnect"))
    expect(page.locator(ROWS, has_text="after reconnect")).to_have_count(1, timeout=15000)


@pytest.mark.covers("UI.read_state", "UI.user_role_view")
def test_user_without_permissions_cannot_mark_or_delete_and_sees_an_empty_mailbox(page, env):
    s, admin, _ = env
    admin.delete_all_messages()
    user = new_user(admin, "bareuser", canMarkMessagesRead=False, canDeleteMessages=False)
    login(page, "bareuser", USER_PASSWORD)
    expect(page.locator(ROWS)).to_have_count(0)   # no rule: nothing is visible, not even with mail on the server
    admin.put(f"/api/admin/users/{user['id']}/access-rules", json={"rules": [{"type": "RECIPIENT_EMAIL", "value": "bareuser@ui.test"}]})
    send(s, make_message(sender="a@ui.test", to=("bareuser@ui.test",), subject="visible"))
    send(s, make_message(sender="a@ui.test", to=("other@ui.test",), subject="foreign"))
    admin.wait_messages(2)
    page.reload()
    expect(page.locator(ROWS)).to_have_count(1)
    api = Api.login(s, "bareuser", USER_PASSWORD)
    mid = api.messages()["results"][0]["id"]
    assert api.delete(f"/api/Messages/{mid}").status_code == 403
    assert api.post("/api/Messages/bulk/markRead", json={"ids": [mid], "read": True}).status_code == 403
    page.goto(s.base + "/#/users")   # an administrator screen opened by its address
    page.wait_for_timeout(700)
    assert page.locator("#pane-users .el-table__row").count() == 0
    assert admin.messages()["rowCount"] == 2


@pytest.mark.covers("UI.mail_folders", "UI.mail_rules")
def test_folder_and_rule_dialogs_refuse_invalid_input(page, env):
    s, admin, _ = env
    admin.delete_all_messages()
    uid = new_user(admin, "folderuser")["id"]
    admin.put(f"/api/admin/users/{uid}/access-rules", json={"rules": [{"type": "RECIPIENT_EMAIL", "value": "folderuser@ui.test"}]})
    send(s, make_message(sender="a@ui.test", to=("folderuser@ui.test",), subject="one"))
    admin.wait_messages(1)
    api = Api.login(s, "folderuser", USER_PASSWORD)
    before = api.get("/api/mail/folders").json()
    login(page, "folderuser", USER_PASSWORD)
    expect(page.locator(ROWS).first).to_be_visible()
    page.get_by_role("button", name="Folders").click()
    for name in ("..", "a/b", "x" * 300):   # S11-004: ".." became a path in the exported archive
        page.locator(".add-root").click()
        page.locator(".el-message-box__input input").fill(name)
        page.locator(".el-message-box__btns .el-button--primary").click()
        page.wait_for_timeout(500)
        if page.locator(".el-message-box:visible").count():
            page.keyboard.press("Escape")
            page.wait_for_timeout(300)
        assert api.get("/api/mail/folders").json() == before, name
    assert api.post("/api/mail/rules", json={"name": "", "conditions": [], "actions": []}).status_code == 400
    assert api.get("/api/mail/rules").json() == []
    assert not page.errors, page.errors


@pytest.mark.covers("UI.import_share", "UI.export_wizard_download")
def test_import_of_a_damaged_file_and_export_of_nothing_are_reported(page, env, tmp_path):
    s, admin, _ = env
    admin.delete_all_messages()
    bad = tmp_path / "damaged.msg"
    bad.write_bytes(b"\xd0\xcf\x11\xe0\xa1\xb1\x1a\xe1" + b"\x00" * 100)
    login(page)
    page.locator(".importmessagesbutton").click()
    dlg = page.locator(".el-dialog", has_text="Import messages")
    dlg.locator("input[type=file]").set_input_files(str(bad))
    with page.expect_response(lambda r: r.url.endswith("/api/messages/import") and r.request.method == "POST") as r:
        dlg.get_by_role("button", name="Import", exact=True).click()
    assert r.value.status < 500
    expect(page.locator(".el-dialog:visible", has_text="Import messages")).to_contain_text("could not be read")
    assert admin.messages()["rowCount"] == 0
    for body in ({"format": "bogus", "mode": "all"}, {"format": "csv", "mode": "bogus"}, {}):
        assert admin.post("/api/exports", json=body).status_code == 400, body


@pytest.mark.covers("UI.log_screens", "UI.entra_form", "UI.admin_users_form", "UI.branding_form")
def test_admin_screens_with_no_results_and_refused_values(page, env):
    s, admin, _ = env
    login(page)
    users = len(admin.get("/api/admin/users").json())
    for body in ({"userName": "", "role": "User"}, {"userName": "x" * 300, "role": "User", "password": USER_PASSWORD, "confirmPassword": USER_PASSWORD},
                 {"userName": "weak", "role": "User", "password": "short", "confirmPassword": "short"},
                 {"userName": "norole", "role": "Emperor", "password": USER_PASSWORD, "confirmPassword": USER_PASSWORD}):
        assert admin.post("/api/admin/users", json=body).status_code == 400, body["userName"][:10]
    assert len(admin.get("/api/admin/users").json()) == users
    page.goto(s.base + "/#/audit")
    expect(page.locator(".el-table__row:visible").first).to_be_visible()
    for path in ("/api/admin/audit", "/api/admin/message-reads"):
        assert admin.get(path, params={"actor": "nobody-has-this-name"}).status_code == 200
        assert admin.get(path, params={"pageSize": 1000000}).status_code == 400
        assert admin.get(path, params={"from": "not-a-date"}).status_code == 400
    assert not page.errors, page.errors
