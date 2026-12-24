import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { previewHostUrl, showInPreviewHost } from "../src/components/utils/previewFrame.ts";

const read = (path: string) => readFileSync(new URL(path, import.meta.url), "utf8");

function fakeHost(search: string, readyState = "complete") {
    const inner = { srcdoc: "" };
    const doc = { location: { search }, readyState, documentElement: { style: { colorScheme: "" } }, querySelector: () => inner };
    return { inner, doc, host: { contentDocument: doc } as unknown as HTMLIFrameElement };
}

test("the message goes into the inner frame, with the colour scheme on the host page", () => {
    const f = fakeHost("");
    assert.equal(showInPreviewHost(f.host, "<p>a</p>", "dark", false), true);
    assert.equal(f.inner.srcdoc, "<p>a</p>");
    assert.equal(f.doc.documentElement.style.colorScheme, "dark");
});

test("a host with the other policy, or none yet, gets nothing", () => {
    for (const [search, remote] of [["", true], ["?remote=1", false]] as const) {
        const f = fakeHost(search);
        assert.equal(showInPreviewHost(f.host, "<p>a</p>", "light", remote), false);
        assert.equal(f.inner.srcdoc, "");
    }
    const loading = fakeHost("", "interactive");
    assert.equal(showInPreviewHost(loading.host, "<p>a</p>", "light", false), false);
    assert.equal(showInPreviewHost(undefined, "<p>a</p>", "light", false), false);
    assert.ok(previewHostUrl(true).endsWith("?remote=1"));
    assert.ok(previewHostUrl(false).endsWith("/preview-frame.html"));
});

test("the host page and the start page have no script or style of their own inside the HTML", () => {
    const host = read("../public/preview-frame.html");
    assert.ok(!/<script/i.test(host));
    assert.match(host, /sandbox="allow-popups allow-popups-to-escape-sandbox"/);
    for (const html of [host, read("../index.html")]) assert.ok(!/\sstyle=|<style/i.test(html));
});
