/** Rendering, search and API browser rules of the wiki. What the articles say is checked in wikiCoverage.test.ts. */
import test from "node:test";
import assert from "node:assert/strict";
import { renderMarkdown, wikiHref } from "../src/wiki/markdown.ts";
import { buildIndex, searchWiki } from "../src/wiki/search.ts";
import { buildCatalog, neighbours, parseArticle, withChangelog, type WikiArticle } from "../src/wiki/catalog.ts";
import { resolveLegacy } from "../src/wiki/legacy.ts";
import { buildRelativeUrl, buildSnippet, isSensitivePath, mayKeepBody, snippetLanguages, TOKEN_PLACEHOLDER } from "../src/wiki/apiRules.ts";
import { loadArticles } from "../scripts/wikiFacts.ts";

test("markdown escapes raw HTML and scripts everywhere", () => {
    const evil = "<img src=x onerror=alert(1)>";
    for (const text of [`${evil} \`${evil}\``, `## ${evil}`, `- ${evil}`, `| a |\n| --- |\n| ${evil} |`, `> [!NOTE]\n> ${evil}`, `\`\`\`${"\n"}${evil}\n\`\`\``, `**${evil}**`, `[${evil}](wiki:users)`,
        `![${evil}](wiki/login.png)`]) {
        const { html } = renderMarkdown(text, { article: "x" });
        assert.ok(!/<img src=x/.test(html), text);
        assert.ok(html.includes("&lt;img"), text);
    }
    assert.ok(!renderMarkdown("<script>alert(1)</script>").html.includes("<script"));
});

test("markdown attributes cannot be left with quotes", () => {
    const { html } = renderMarkdown("![a\" onload=\"alert(1)](wiki/login.png) [x](#/wiki\"onclick=alert(1))");
    assert.ok(!/ onload="/.test(html));
    assert.ok(!html.includes("<a "));
});

test("markdown drops dangerous link schemes and keeps the label", () => {
    for (const url of ["javascript:alert(1)", "JaVaScRiPt:alert(1)", "data:text/html,x", "vbscript:x", "file:///etc/passwd", "//evil.example/x", "http://insecure.example/", "../secret", "wiki:../x", "/api/../setup"]) {
        const { html } = renderMarkdown(`[click](${url})`);
        assert.ok(!html.includes("<a "), url);
        assert.ok(html.includes("click"));
    }
});

test("markdown keeps only links into the app, /api links and https links", () => {
    assert.ok(renderMarkdown("[a](wiki:users#permissions)").html.includes('href="#/wiki/users?section=permissions"'));
    assert.ok(renderMarkdown("[a](/api/v1/swagger.json)").html.includes('href="/api/v1/swagger.json"'));
    assert.ok(renderMarkdown("[a](https://example.com/x)").html.includes('rel="noopener noreferrer"'));
    assert.equal(wikiHref("wiki:"), "#/wiki");
    assert.equal(wikiHref("wiki:A b"), null);
});

test("markdown images only from the bundled wiki folder, with a fixed size", () => {
    assert.match(renderMarkdown("![x](wiki/login.png)").html, /<img src="wiki\/login\.png"[^>]* width="\d+" height="\d+"/);
    for (const url of ["https://evil.example/a.png", "wiki/../secret.png", "/etc/passwd", "wiki/a.svg", "data:image/png;base64,AA"]) {
        assert.ok(!renderMarkdown(`![x](${url})`).html.includes("<img"), url);
    }
});

test("markdown does not interpret markup inside code", () => {
    const { html } = renderMarkdown("`**a** [b](wiki:users)`\n\n```json\n# no heading\n{ \"a\": \"<b>\" }\n```");
    assert.ok(html.includes("<code>**a** [b](wiki:users)</code>"));
    assert.ok(!html.includes("<h1"));
    assert.ok(html.includes("&lt;b&gt;"));
});

test("markdown renders nested lists, numbered lists, tables and callouts", () => {
    const list = renderMarkdown("1. one\n   - inner\n2. two").html;
    assert.equal(list.match(/<ol/g)?.length, 1, "the numbers go on after the inner list");
    assert.ok(/<ul/.test(list));
    const table = renderMarkdown("| a | b |\n| --- | --- |\n| `x|y` | 1 \\| 2 |").html;
    assert.equal(table.match(/<td/g)?.length, 2);
    const note = renderMarkdown("> [!WARNING]\n> Careful").html;
    assert.ok(note.includes("Warning") && note.includes("Careful"));
});

test("headings get stable, unique ids without markup and diacritics", () => {
    const { headings } = renderMarkdown("# Users\n## Users\n## `Port` and **TLS**\n## Zażółć gęślą");
    assert.deepEqual(headings.map(h => h.id), ["users", "users-2", "port-and-tls", "zazolc-gesla"]);
    assert.equal(headings[2].text, "Port and TLS");
});

const article = (slug: string, title: string, text: string, more: Partial<WikiArticle> = {}): WikiArticle => ({
    ...parseArticle("smtp", slug, `---\ntitle: ${title}\nsummary: About ${slug}.\n---\n${text}`), ...more,
});

test("a broken article is refused, not hidden", () => {
    const ok = "---\ntitle: A\nsummary: B\n---\ntext";
    assert.equal(buildCatalog({ "smtp/a.md": ok }).length, 1);
    assert.throws(() => buildCatalog({ "smtp/a.md": "text" }), /front matter/);
    assert.throws(() => buildCatalog({ "smtp/a.md": ok.replace("summary: B\n", "") }), /required/);
    assert.throws(() => buildCatalog({ "smtp/a.md": ok.replace("title", "tilte") }), /unknown/);
    assert.throws(() => buildCatalog({ "nowhere/a.md": ok }), /category/);
    assert.throws(() => buildCatalog({ "smtp/a.md": ok, "imap/a.md": ok, "messages/a.md": ok }), /category|duplicate/);
});

test("previous and next follow the menu", () => {
    const all = loadArticles();
    assert.equal(neighbours(all, all[0].slug).previous, null);
    assert.equal(neighbours(all, all[0].slug).next?.slug, all[1].slug);
    assert.equal(neighbours(all, all.at(-1)!.slug).next, null);
    assert.deepEqual(neighbours(all, "no-such-article"), { previous: null, next: null });
});

test("the change history shows the change log of the repository", () => {
    const a = withChangelog(article("changelog", "Change log", "Intro"), "# Changelog\n\n## [Unreleased]\n- new");
    assert.ok(a.text.startsWith("Intro") && a.text.includes("## [Unreleased]") && !a.text.includes("# Changelog"));
});

test("old addresses lead to an article, also with an unknown section", () => {
    assert.deepEqual(resolveLegacy("user", "searching"), { article: "search-messages", section: "" });
    assert.ok(resolveLegacy("admin", "no-such-section"));
    assert.equal(resolveLegacy("no-such-page", ""), null);
});

test("API browser builds only relative /api URLs", () => {
    const p = [{ name: "id" }];
    assert.equal(buildRelativeUrl("/api/Messages/{id}", p, [], { id: "abc" }, {}), "api/Messages/abc");
    assert.equal(buildRelativeUrl("/api/Messages/{id}", p, [], { id: "a/b" }, {}), "api/Messages/a%2Fb");
    assert.equal(buildRelativeUrl("/api/Messages/{id}", p, [], {}, {}), null, "missing path value");
    assert.equal(buildRelativeUrl("/api/Messages/{id}", p, [], { id: ".." }, {}), null, "dot segments");
    assert.equal(buildRelativeUrl("https://evil.example/api/x", [], [], {}, {}), null);
    assert.equal(buildRelativeUrl("//evil.example/api/x", [], [], {}, {}), null);
    assert.equal(buildRelativeUrl("/other/x", [], [], {}, {}), null);
    assert.equal(buildRelativeUrl("/api/x", [], [{ name: "q" }], {}, { q: "a b&c" }), "api/x?q=a+b%26c");
});

test("sensitive endpoints are recognised so their bodies are never stored", () => {
    for (const path of ["/api/account/password", "/api/account/login", "/api/tokens", "/api/admin/entra", "/api/Account/me"]) {
        assert.ok(isSensitivePath(path), path);
    }
    for (const path of ["/api/Messages", "/api/exports"]) { assert.ok(!isSensitivePath(path), path); }
});

test("external-system snippets use the token placeholder, this server's URL and every language", () => {
    for (const l of snippetLanguages) {
        const text = buildSnippet(l.id, { method: "get", url: "https://mail.example/api/messages?pageSize=5" });
        assert.ok(text.includes(TOKEN_PLACEHOLDER), l.id);
        assert.ok(text.includes("https://mail.example/api/messages?pageSize=5"), l.id);
        assert.ok(!/cookie|xsrf/i.test(text), l.id);
    }
});

test("snippets carry JSON bodies of changing requests, quoted for the shell", () => {
    const curl = buildSnippet("curl", { method: "post", url: "https://m.example/api/x", body: "{\"a\":\"it's\"}" });
    assert.ok(curl.includes("-X POST"));
    assert.ok(curl.includes("Content-Type: application/json"));
    assert.ok(curl.includes("'{\"a\":\"it'\\''s\"}'"));
    assert.ok(buildSnippet("python", { method: "put", url: "https://m.example/api/x", body: "{}" }).includes("data="));
    assert.ok(!buildSnippet("javascript", { method: "get", url: "https://m.example/api/x", body: "{}" }).includes("body:"));
});

test("snippets never include bodies of sensitive endpoints", () => {
    for (const l of snippetLanguages) {
        const text = buildSnippet(l.id, { method: "post", url: "https://m.example/api/account/change-password", body: "{\"newPassword\":\"hunter2hunter2\"}" });
        assert.ok(!text.includes("hunter2"), l.id);
    }
});

test("bodies with secrets are not kept, whatever the path is", () => {
    assert.ok(mayKeepBody("/api/messages/search", "{\"text\":\"abc\"}"));
    assert.ok(mayKeepBody("/api/messages/search", ""));
    for (const body of ["{\"password\":\"x\"}", "{\"a\":[{\"clientSecret\":\"x\"}]}", "not json with password=x"]) { assert.ok(!mayKeepBody("/api/exports", body), body); }
    assert.ok(!mayKeepBody("/api/admin/relay-rules", "{\"a\":1}"));
});

const found = (query: string, index = buildIndex(loadArticles())) => searchWiki(index, query).results.map(r => r.article);

test("search finds titles, content, settings, error messages, functions and API paths", () => {
    const index = buildIndex(loadArticles());
    for (const [query, expected] of [["relay rules", "relay-rules"], ["MaxRecipientsPerMessage", "server-settings"], ["--smtpport", "command-line"], ["FAKESMTP-25005", "msi-reference"],
        ["Too many recipients", "error-messages"], ["passkey", "passkeys"], ["message.deleted", "audit-log"], ["api/messages", "api-messages"], ["export pst", "export-formats"]]) {
        assert.ok(found(query, index).slice(0, 8).includes(expected), `${query}: ${found(query, index).slice(0, 8)}`);
    }
});

test("search ignores case and accepts Polish words with and without diacritics", () => {
    const index = buildIndex(loadArticles());
    assert.deepEqual(found("IMAP SERVER", index), found("imap server", index));
    assert.deepEqual(found("załączniki", index), found("zalaczniki", index));
    for (const [query, expected] of [["hasło", "change-password"], ["reguły dostępu", "access-rules"], ["USUŃ", "delete-messages"], ["dziennik", "server-log"]]) {
        assert.ok(found(query, index).includes(expected), `${query}: ${found(query, index)}`);
    }
});

test("search ranks a title above a passing mention and names the section", () => {
    const index = buildIndex([article("a", "Alpha", "intro\n## Other\nfolders are mentioned in passing"), article("folders", "Folders", "## Create\nCreate them here"), article("b", "Beta", "## Folders\nhow")]);
    const { results } = searchWiki(index, "folders");
    assert.equal(results[0].article, "folders");
    assert.ok(results.findIndex(r => r.article === "b") < results.findIndex(r => r.article === "a"));
    assert.equal(results.find(r => r.article === "b")!.id, "folders");
});

test("search corrects a typing error and says so; nonsense finds nothing", () => {
    const index = buildIndex(loadArticles());
    const typo = searchWiki(index, "certficate");
    assert.ok(typo.results.length > 0);
    assert.match(typo.corrected, /certificate/);
    assert.deepEqual(searchWiki(index, "qqqwwwzzz").results, []);
    for (const query of ["", " ", "x", "((((", "<script>"]) { searchWiki(index, query); }
    assert.deepEqual(searchWiki(index, "").results, []);
});

test("search answers fast enough to search while typing", () => {
    const index = buildIndex(loadArticles());
    const start = performance.now();
    for (let i = 0; i < 20; i++) { searchWiki(index, "relay rule certificate"); }
    assert.ok((performance.now() - start) / 20 < 100, `${(performance.now() - start) / 20} ms`);
});
