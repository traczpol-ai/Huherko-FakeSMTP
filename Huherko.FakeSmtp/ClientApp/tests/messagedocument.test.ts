import test from "node:test";
import assert from "node:assert/strict";
import { messageDocument, metaContents, styleSheets } from "../src/components/utils/messageDocument.ts";

const options = { policy: "script-src 'none'", dark: true, colorScheme: null };

test("the policy comes before everything of the message", () => {
    for (const html of ["<p>a</p>", "<!DOCTYPE html><html><head><title>t</title></head><body>a</body></html>", "<!-- c --><script>1</script>", ""]) {
        const doc = messageDocument(html, options);
        assert.ok(doc.startsWith(`<!DOCTYPE html><meta http-equiv="Content-Security-Policy" content="script-src 'none'">`), doc);
        assert.ok(doc.endsWith(html));
    }
});

test("base tags of the message are removed, links open in a new tab", () => {
    const doc = messageDocument('<head><BASE href="http://x.test/" target=_self><basefont></head>', options);
    assert.equal(doc.match(/<base\b/gi)?.length, 1);
    assert.match(doc, /<base target="_blank">/);
    assert.match(doc, /<basefont>/);
});

test("colour scheme queries are pinned only inside style elements", () => {
    const query = "@media (prefers-color-scheme: dark) { p { color: red } }";
    const doc = messageDocument(`<style type="text/css">${query}</style><p>${query}</p><style>${query}`, options);
    assert.equal(doc.match(/min-width: 0px/g)?.length, 2);
    assert.equal(doc.match(/prefers-color-scheme: dark/g)?.length, 1);
});

test("text with replacement patterns stays as it is", () => {
    assert.ok(messageDocument("<style>a { content: '$&$1' }</style>$&", options).endsWith("<style>a { content: '$&$1' }</style>$&"));
});

test("the scheme of the preview wins over the one of the message", () => {
    const doc = messageDocument('<meta name="color-scheme" content="light">', { ...options, colorScheme: "dark light" });
    assert.deepEqual(metaContents(doc, "color-scheme"), ["dark light", "light"]); // browsers use the first one
    assert.match(doc, /color-scheme: dark light !important/);
});

test("meta tags and style sheets are found in different spellings", () => {
    const html = `<META content='light dark' NAME=color-scheme><meta name="supported-color-schemes" content="light > dark"/><meta name="color-scheme-x" content="no">`;
    assert.deepEqual(metaContents(html, "color-scheme"), ["light dark"]);
    assert.deepEqual(metaContents(html, "supported-color-schemes"), ["light > dark"]);
    assert.deepEqual(styleSheets("<style>a{}</style><STYLE media=x>b{}</STYLE><style>c{}"), ["a{}", "b{}", "c{}"]);
});
