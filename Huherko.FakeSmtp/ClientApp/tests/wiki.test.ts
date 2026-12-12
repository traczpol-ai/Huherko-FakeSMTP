import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync, existsSync } from "node:fs";
import { renderMarkdown } from "../src/wiki/markdown.ts";
import { searchWiki } from "../src/wiki/search.ts";
import { buildRelativeUrl, isSensitivePath } from "../src/wiki/apiRules.ts";

test("markdown escapes raw HTML and scripts", () => {
    const { html } = renderMarkdown("<script>alert(1)</script> <img src=x onerror=alert(1)>\n\n`<b>`");
    assert.ok(!html.includes("<script"));
    assert.ok(!html.includes("<img"));
    assert.ok(html.includes("&lt;script&gt;"));
});

test("markdown drops dangerous link schemes and keeps the label", () => {
    for (const url of ["javascript:alert(1)", "data:text/html,x", "vbscript:x", "//evil.example/x", "http://insecure.example/"]) {
        const { html } = renderMarkdown(`[click](${url})`);
        assert.ok(!html.includes("<a "), url);
        assert.ok(html.includes("click"));
    }
});

test("markdown keeps only local app links, /api links and https links", () => {
    assert.ok(renderMarkdown("[a](#/wiki/user)").html.includes('href="#/wiki/user"'));
    assert.ok(renderMarkdown("[a](/api/v1/swagger.json)").html.includes('href="/api/v1/swagger.json"'));
    const ext = renderMarkdown("[a](https://example.com/x)").html;
    assert.ok(ext.includes('rel="noopener noreferrer"'));
});

test("markdown images only from the bundled wiki folder", () => {
    assert.ok(renderMarkdown("![x](wiki/login.png)").html.includes('<img src="wiki/login.png"'));
    for (const url of ["https://evil.example/a.png", "wiki/../secret.png", "/etc/passwd", "wiki/a.svg"]) {
        assert.ok(!renderMarkdown(`![x](${url})`).html.includes("<img"), url);
    }
});

test("markdown headings get stable ids", () => {
    const { headings } = renderMarkdown("# Exporting messages\n## API browser");
    assert.deepEqual(headings.map(h => h.id), ["exporting-messages", "api-browser"]);
});

test("every wiki image referenced by the pages exists in public/wiki", () => {
    for (const page of ["user", "admin", "clients", "install", "api", "reference"]) {
        const text = readFileSync(new URL(`../src/wiki/${page}.md`, import.meta.url), "utf8");
        for (const m of text.matchAll(/!\[[^\]]*\]\((wiki\/[\w-]+\.png)\)/g)) {
            assert.ok(existsSync(new URL(`../public/${m[1]}`, import.meta.url)), `${page}.md -> ${m[1]}`);
        }
    }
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

<<<<<<< HEAD
import { buildSnippet, snippetLanguages, TOKEN_PLACEHOLDER } from "../src/wiki/apiRules.ts";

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
=======
test("markdown duplicate headings get unique ids", () => {
    const { headings } = renderMarkdown("# Users\n## Users\n## Users");
    assert.deepEqual(headings.map(h => h.id), ["users", "users-2", "users-3"]);
});

test("every wiki page has a heading, and section links between pages point at existing headings", () => {
    const pages = ["user", "admin", "clients", "install", "api", "reference"];
    const ids: Record<string, Set<string>> = {};
    const texts: Record<string, string> = {};
    for (const p of pages) {
        texts[p] = readFileSync(new URL(`../src/wiki/${p}.md`, import.meta.url), "utf8");
        const { headings } = renderMarkdown(texts[p]);
        assert.ok(headings.length > 3, p);
        ids[p] = new Set(headings.map(h => h.id));
    }
    for (const p of pages) {
        for (const m of texts[p].matchAll(/\]\(#\/wiki\/(\w+)(?:\?section=([\w-]+))?\)/g)) {
            assert.ok(ids[m[1]], `${p}.md links to unknown page ${m[1]}`);
            if (m[2]) { assert.ok(ids[m[1]].has(m[2]), `${p}.md -> ${m[1]}?section=${m[2]}`); }
        }
    }
});

test("wiki search finds sections across pages and ranks heading hits first", () => {
    const pages = [
        { key: "a", title: "A", text: "# Alpha\nintro\n## Folders\nCreate folders here\n## Other\nfolders are mentioned in passing" },
        { key: "b", title: "B", text: "# Beta\nnothing" },
    ];
    const r = searchWiki(pages, "folders");
    assert.equal(r[0].heading, "Folders");
    assert.equal(r[0].id, "folders");
    assert.ok(r.length >= 2);
    assert.deepEqual(searchWiki(pages, "x"), [], "too short");
    assert.deepEqual(searchWiki(pages, "zzzzzz"), []);
>>>>>>> 76d1c6e2 (docs(wiki): describe every function in detail, add clients, install and REST reference pages with whole-wiki search)
});
