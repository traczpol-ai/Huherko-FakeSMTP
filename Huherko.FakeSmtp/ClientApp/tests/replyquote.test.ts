import test from "node:test";
import assert from "node:assert/strict";
import { replyBodyHtml } from "../src/components/utils/replyQuote.ts";

test("sender address in angle brackets stays visible in the quote header", () => {
    const html = replyBodyHtml("2026-12-22", '"Alice" <alice@example.com>', "<p>hi</p>");
    assert.match(html, /&quot;Alice&quot; &lt;alice@example\.com&gt; wrote:/);
    assert.match(html, /<blockquote type="cite"><p>hi<\/p><\/blockquote>$/);
});

test("markup in the From header is text, not HTML (S11-016)", () => {
    const html = replyBodyHtml("2026-12-22", '"<img src=https://tracker.example.test/x onerror=alert(1)>" <a@example.com>', "");
    assert.doesNotMatch(html, /<img/i);
});

test("missing sender and date do not break the reply", () => {
    assert.equal(replyBodyHtml(null, undefined, ""), '<br/><br/>On   wrote:<br/><br/><blockquote type="cite"></blockquote>');
});
