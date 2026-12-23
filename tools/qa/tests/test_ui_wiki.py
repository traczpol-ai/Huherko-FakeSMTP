"""The built-in wiki in a real browser: opening, navigation, search, links, rendering, phone and tablet, permissions, offline use."""
import re
import threading
from pathlib import Path

import pytest

from harness import Api, Server, make_message, send
from test_ui import browser, login, page, pytest_runtest_makereport, ui_server  # noqa: F401  (fixtures and hook)

playwright = pytest.importorskip("playwright.sync_api")
from playwright.sync_api import expect  # noqa: E402

pytestmark = pytest.mark.layer("ui")
ARTICLES = Path(__file__).resolve().parents[3] / "Huherko.FakeSmtp" / "ClientApp" / "src" / "wiki" / "articles"
ALL = sorted(p.stem for p in ARTICLES.glob("*/*.md"))
USER, USER_PASSWORD = "wikiuser", "Wiki-User-Pass-2026!"


def heading(pg, text):
    return expect(pg.locator(".wiki-article h1").first).to_have_text(text)


def go(pg, path):
    pg.goto(f"{pg.base}/#/{path}")


def in_view(pg, element_id):
    """True when the heading is at the top of the scrolled text."""
    return pg.evaluate("""id => { const b = document.querySelector('.wiki-body').getBoundingClientRect(), h = document.querySelector(`.wiki-content [id="${id}"]`)?.getBoundingClientRect();
        const body = document.querySelector('.wiki-body'), end = body.scrollTop + body.clientHeight >= body.scrollHeight - 2;
        return !!h && h.top >= b.top - 5 && (h.top <= b.top + 80 || (end && h.top < b.bottom)); }""", element_id)


def wait_in_view(pg, element_id):
    for _ in range(40):
        if in_view(pg, element_id):
            return
        pg.wait_for_timeout(100)
    raise AssertionError(f"#{element_id} is not in view")


@pytest.fixture(scope="module")
def user_account(ui_server):  # noqa: F811
    srv, api = ui_server
    api.create_user(USER, "Temporary-Pass-Green-2026", mustChangePassword=False)
    s = Api.login(srv, USER, "Temporary-Pass-Green-2026")
    s.post("/api/account/change-password", json={"currentPassword": "Temporary-Pass-Green-2026", "newPassword": USER_PASSWORD, "confirmPassword": USER_PASSWORD})
    return USER, USER_PASSWORD


@pytest.mark.covers("UI.wiki_navigation", "UI.api_browser_wiki")
def test_wiki_tab_opens_the_home_page_with_all_categories(page):  # noqa: F811
    login(page)
    page.locator("#maintabs .el-tabs__item", has_text=re.compile(r"^\s*Wiki\s*$")).click()
    expect(page.locator("#wiki-home h1")).to_contain_text("documentation")
    assert page.locator(".wiki-card").count() == 13
    page.locator(".wiki-card a", has_text="Relay rules").first.click()
    heading(page, "Relay rules")
    assert page.url.endswith("#/wiki/relay-rules")
    assert not page.errors and not page.bad_responses, (page.errors, page.bad_responses)


@pytest.mark.covers("UI.wiki_navigation")
def test_every_article_renders_without_errors(page):  # noqa: F811
    login(page)
    assert len(ALL) >= 100
    problems = []
    for slug in ALL:
        go(page, "wiki/" + slug)
        expect(page.locator(f"article[data-article='{slug}']")).to_be_visible()
        state = page.evaluate("""() => { const c = document.querySelector('.wiki-content'), t = c.innerText;
            const w = document.createTreeWalker(c, NodeFilter.SHOW_TEXT); let raw = [];
            while (w.nextNode()) { const n = w.currentNode; if (!n.parentElement.closest('code, pre') && /\\]\\(|\\*\\*|^#{2,4} |^\\| /.test(n.textContent)) raw.push(n.textContent.slice(0, 80)); }
            return { length: t.length, raw, wide: c.scrollWidth > c.clientWidth + 1, ids: [...c.querySelectorAll('[id]')].map(e => e.id) }; }""")
        if state["length"] < 300 or state["raw"] or state["wide"] or len(set(state["ids"])) != len(state["ids"]):
            problems.append((slug, state["length"], state["raw"][:2], state["wide"]))
        if page.context.browser.browser_type.name == "webkit":
            page.wait_for_timeout(300)  # WebKit allows 100 changes of the address in 10 seconds; no person opens articles that fast
    assert not problems, problems
    assert not page.errors and not page.bad_responses, (page.errors, page.bad_responses)


@pytest.mark.covers("UI.wiki_navigation")
def test_all_pictures_load(page):  # noqa: F811
    login(page)
    slugs = [p.stem for p in sorted(ARTICLES.glob("*/*.md")) if re.search(r"!\[[^\]]+\]\(wiki/[\w-]+\.png\)", re.sub(r"```.*?```|`[^`\n]+`", "", p.read_text(encoding="utf-8"), flags=re.S))]
    assert slugs
    for slug in slugs:
        go(page, "wiki/" + slug)
        expect(page.locator(f"article[data-article='{slug}'] .wiki-img").first).to_be_attached()
        page.wait_for_function("() => [...document.querySelectorAll('.wiki-img')].every(i => i.complete && i.naturalWidth > 0)")


@pytest.mark.covers("UI.wiki_navigation")
def test_toc_same_link_twice_breadcrumbs_and_pager(page):  # noqa: F811
    login(page)
    go(page, "wiki/server-settings")
    expect(page.locator("article[data-article='server-settings']")).to_be_visible()
    toc = page.locator(".wiki-toc a", has_text=re.compile("^TLS$")).first
    if not toc.is_visible():
        page.locator(".wiki-toc-inline summary").click()
        toc = page.locator(".wiki-toc-inline a", has_text=re.compile("^TLS$")).first
    toc.click()
    page.wait_for_url(re.compile(r"section=tls$"))
    wait_in_view(page, "tls")
    page.evaluate("document.querySelector('.wiki-body').scrollTop = 0")
    toc.click()  # the address is the same, the page must scroll all the same
    wait_in_view(page, "tls")
    page.locator(".wiki-next").click()
    expect(page.locator("article[data-article='other-settings']")).to_be_visible()
    assert page.evaluate("document.querySelector('.wiki-body').scrollTop") == 0, "a new article starts at the top"
    page.locator(".wiki-previous").click()
    heading(page, "Server settings")
    page.go_back()
    heading(page, "Other settings")
    page.locator(".wiki-breadcrumbs a", has_text="Configuration").click()
    expect(page.locator("[data-category='configuration'][open] a", has_text="Command line")).to_be_visible()
    page.locator(".wiki-breadcrumbs a", has_text="Wiki").click()
    expect(page.locator("#wiki-home")).to_be_visible()


@pytest.mark.covers("UI.wiki_navigation")
@pytest.mark.parametrize("old,article", [("user", "screen-overview"), ("admin", None), ("clients", None), ("install", None), ("api", None), ("reference", None),
                                         ("user?section=searching", "search-messages")])
def test_old_addresses_still_work(page, old, article):  # noqa: F811
    login(page)
    go(page, "wiki/" + old)
    expect(page.locator("article.wiki-article")).to_be_visible()
    slug = page.locator("article.wiki-article").get_attribute("data-article")
    assert slug in ALL and (article is None or slug == article)


@pytest.mark.covers("UI.wiki_navigation")
@pytest.mark.parametrize("address", ["no-such-article", "..%2F..%2Fappsettings.json", "%3Cimg%20src%3Dx%20onerror%3Dalert(1)%3E"])
def test_unknown_article_is_explained_and_harmless(page, address):  # noqa: F811
    login(page)
    go(page, "wiki/" + address)
    expect(page.locator("#wiki-not-found")).to_contain_text("Article not found")
    assert page.locator("#wiki-not-found img").count() == 0
    page.locator("#wiki-not-found a").click()
    expect(page.locator("#wiki-home")).to_be_visible()
    assert not page.errors, page.errors


@pytest.mark.covers("UI.wiki_search")
@pytest.mark.parametrize("query,article", [("MaxRecipientsPerMessage", "server-settings"), ("RELAY rules", "relay-rules"), ("FAKESMTP-25005", "msi-reference"),
                                           ("hasło", "change-password"), ("haslo", "change-password"), ("reguły dostępu", "access-rules")])
def test_search_finds_and_opens(page, query, article):  # noqa: F811
    login(page)
    go(page, "wiki")
    page.fill("#wiki-search", query)
    hit = page.locator(f"#wiki-results a[href^='#/wiki/{article}']").first
    expect(hit).to_be_visible()
    hit.click()
    expect(page.locator(f"article[data-article='{article}']")).to_be_visible()


@pytest.mark.covers("UI.wiki_search")
def test_search_keyboard_typing_error_and_no_results(page):  # noqa: F811
    login(page)
    go(page, "wiki")
    box = page.locator("#wiki-search")
    box.fill("certficate")
    expect(page.locator(".wiki-result-count")).to_contain_text("certificate")
    box.press("ArrowDown"); box.press("Enter")
    expect(page.locator("article.wiki-article")).to_be_visible()
    box.fill("<img src=x onerror=alert(1)> qqqwwwzzz")
    expect(page.locator(".wiki-result-count")).to_contain_text("No results")
    assert page.locator("#wiki-results img").count() == 0
    box.press("Escape")
    expect(page.locator(".wiki-nav-home")).to_be_visible()
    assert not page.errors, page.errors


@pytest.mark.covers("UI.wiki_navigation")
def test_a_user_sees_no_administrator_articles(page, user_account):  # noqa: F811
    login(page, *user_account)
    go(page, "wiki")
    expect(page.locator("#wiki-home .wiki-muted")).to_be_visible()
    assert page.locator(".wiki-card a[href='#/wiki/server-settings']").count() == 0
    page.fill("#wiki-search", "MaxRecipientsPerMessage")
    page.wait_for_timeout(300)
    assert page.locator("#wiki-results a[href^='#/wiki/server-settings']").count() == 0
    go(page, "wiki/server-settings")
    expect(page.locator("#wiki-admin-only")).to_contain_text("only shown to administrators")
    go(page, "wiki/search-messages")
    expect(page.locator("article[data-article='search-messages']")).to_be_visible()
    assert not page.errors and not page.bad_responses, (page.errors, page.bad_responses)


@pytest.mark.covers("UI.wiki_navigation", "UI.settings_dialog")
@pytest.mark.parametrize("route,article", [("users", "users"), ("sessions", "sessions"), ("serverlog", "server-log"), ("audit", "audit-log"), ("message-reads", "read-log"),
                                           ("diagnostics", "diagnostics-screen"), ("listeners", "listeners"), ("tls-certificate", "tls-certificate"), ("relay-rules", "relay-rules"), ("messages", "message-list")])
def test_help_link_of_a_screen_opens_its_article(page, route, article):  # noqa: F811
    login(page)
    go(page, route)
    link = page.locator(f"a[href^='#/wiki/{article}']:visible").first
    expect(link).to_be_visible()
    target = link.get_attribute("target")
    if target == "_blank":
        with page.context.expect_page() as other:
            link.click()
        expect(other.value.locator(f"article[data-article='{article}']")).to_be_visible()
    else:
        link.click()
        expect(page.locator(f"article[data-article='{article}']")).to_be_visible()


@pytest.mark.covers("UI.wiki_responsive", "UI.responsive")
@pytest.mark.parametrize("width,height", [(360, 740), (768, 1024), (1920, 1080)])
@pytest.mark.parametrize("scheme", ["light", "dark"])
def test_wiki_on_phone_tablet_and_desktop(browser, ui_server, width, height, scheme):  # noqa: F811
    srv, _ = ui_server
    ctx = browser.new_context(viewport={"width": width, "height": height}, color_scheme=scheme)
    pg = ctx.new_page(); pg.base = srv.base
    try:
        login(pg)
        go(pg, "wiki/server-settings")
        expect(pg.locator("article[data-article='server-settings']")).to_be_visible()
        assert pg.evaluate("document.documentElement.scrollWidth <= window.innerWidth"), "no sideways scrolling of the page"
        if width < 760:
            assert not pg.locator("#wiki-nav").is_visible()
            pg.locator(".wiki-menu-button").click()
            pg.fill("#wiki-search", "retention")
            pg.locator("#wiki-results a").first.click()
            expect(pg.locator("#wiki-nav")).to_be_hidden()
        else:
            expect(pg.locator("#wiki-search")).to_be_visible()
        contrast = pg.evaluate("""() => { const rgb = c => c.match(/[\\d.]+/g).slice(0, 3).map(Number), lum = c => { const v = rgb(c).map(x => (x /= 255) <= .03928 ? x / 12.92 : ((x + .055) / 1.055) ** 2.4); return .2126 * v[0] + .7152 * v[1] + .0722 * v[2]; };
            const p = document.querySelector('.wiki-content p') ?? document.querySelector('.wiki-content td'); let b = p; while (b && getComputedStyle(b).backgroundColor === 'rgba(0, 0, 0, 0)') b = b.parentElement;
            const [x, y] = [lum(getComputedStyle(p).color), lum(b ? getComputedStyle(b).backgroundColor : 'rgb(255,255,255)')].sort((m, n) => n - m); return (x + .05) / (y + .05); }""")
        assert contrast >= 4.5, contrast
    finally:
        ctx.close()


@pytest.mark.covers("UI.wiki_offline", "UI.csp_enforced")
def test_wiki_needs_no_other_server_and_no_api(page):  # noqa: F811
    login(page)
    requests = []
    page.on("request", lambda r: requests.append(r.url))
    for slug in ("how-it-works", "messages-does-not-exist", "api-overview", "message-list"):
        go(page, "wiki/" + slug)
        page.wait_for_timeout(200)
    page.fill("#wiki-search", "relay")
    expect(page.locator("#wiki-results a").first).to_be_visible()
    assert all(u.startswith((page.base, "data:", "blob:", page.base.replace("http", "ws"))) for u in requests), requests
    page.context.set_offline(True)
    page.fill("#wiki-search", "retention")
    page.locator("#wiki-results a").first.click()
    expect(page.locator("article.wiki-article")).to_be_visible()


@pytest.mark.covers("UI.wiki_offline", "SMTP.receive")
def test_mail_arrives_while_the_wiki_is_used(browser):  # noqa: F811
    srv = Server().start()
    ctx = browser.new_context()
    try:
        api = srv.admin()
        errors = []

        def deliver():
            try:
                for i in range(60):
                    send(srv, make_message(subject=f"during wiki {i}"))
            except Exception as ex:  # noqa: BLE001  (reported below)
                errors.append(repr(ex))

        pg = ctx.new_page(); pg.base = srv.base
        login(pg)
        worker = threading.Thread(target=deliver); worker.start()
        for slug in ALL[:40]:
            go(pg, "wiki/" + slug)
            expect(pg.locator(f"article[data-article='{slug}']")).to_be_visible()
        worker.join(60)
        assert not errors and not worker.is_alive(), errors
        api.wait_messages(60)
    finally:
        ctx.close(); srv.cleanup()


@pytest.mark.covers("UI.wiki_navigation")
@pytest.mark.parametrize("path", ["/wiki/../appsettings.json", "/wiki/%2e%2e/%2e%2e/appsettings.json", "/wiki/..%5c..%5cappsettings.json", "/articles/security/users.md", "/src/wiki/articles/security/users.md"])
def test_wiki_folder_serves_no_other_files(ui_server, path):  # noqa: F811
    import http.client
    srv, _ = ui_server
    c = http.client.HTTPConnection("127.0.0.1", srv.http_port, timeout=10)
    c.request("GET", path)
    r = c.getresponse()
    body = r.read().decode(errors="replace")
    assert "ServerOptions" not in body and "\ntitle:" not in body, (path, r.status, body[:200])
