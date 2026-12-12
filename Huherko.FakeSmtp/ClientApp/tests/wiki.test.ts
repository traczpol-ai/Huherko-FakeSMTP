import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync, existsSync } from "node:fs";
import { renderMarkdown } from "../src/wiki/markdown.ts";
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
    for (const page of ["user", "admin", "api"]) {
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
