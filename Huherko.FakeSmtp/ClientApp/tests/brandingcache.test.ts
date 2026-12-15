import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";
import { brandingCacheKey, loadCachedBranding, storeCachedBranding, defaultProductName } from "../src/brandingRules.ts";

function memory(initial?: string) {
    const data = new Map<string, string>();
    if (initial !== undefined) data.set(brandingCacheKey, initial);
    return { getItem: (k: string) => data.get(k) ?? null, setItem: (k: string, v: string) => void data.set(k, v) };
}

test("empty or broken cache gives null", () => {
    assert.equal(loadCachedBranding(memory()), null);
    assert.equal(loadCachedBranding(memory("{nope")), null);
    assert.equal(loadCachedBranding(null), null);
});

test("stored branding is read back", () => {
    const s = memory();
    storeCachedBranding(s, { productName: "Moja Poczta", isCustomName: true, logoUrl: "api/branding/logo?v=2" });
    assert.deepEqual(loadCachedBranding(s), { productName: "Moja Poczta", isCustomName: true, logoUrl: "api/branding/logo?v=2" });
});

test("restoring default overwrites the custom cache", () => {
    const s = memory();
    storeCachedBranding(s, { productName: "Moja Poczta", isCustomName: true });
    storeCachedBranding(s, null);
    assert.equal(loadCachedBranding(s)!.productName, defaultProductName);
    assert.equal(loadCachedBranding(s)!.isCustomName, false);
});

// Skrypt startowy w index.html czyta ten sam klucz i podmienia tytuł oraz splash, zanim załaduje się aplikacja.
const html = readFileSync(new URL("../index.html", import.meta.url), "utf8");
const script = /<script type="text\/javascript">((?:(?!<\/script>)[\s\S])*?fakesmtp-branding(?:(?!<\/script>)[\s\S])*?)<\/script>/.exec(html)![1];

function splash(stored: object | null) {
    const children: any[] = [];
    const logos = {
        innerHTML: "<default>",
        appendChild: (c: any) => children.push(c),
    };
    const doc = {
        title: defaultProductName,
        getElementById: (id: string) => (id === "splashlogos" ? logos : null),
        createElement: (tag: string) => ({ tag, style: {} as any }),
    };
    runInNewContext(script, {
        window: { localStorage: { getItem: (k: string) => (k === brandingCacheKey && stored ? JSON.stringify(stored) : null) } },
        document: doc,
    });
    return { doc, logos, children };
}

test("index.html uses the same cache key as the app", () => assert.ok(script.includes(`"${brandingCacheKey}"`)));
test("splash: no cache keeps the default", () => {
    const r = splash(null);
    assert.equal(r.doc.title, defaultProductName);
    assert.equal(r.logos.innerHTML, "<default>");
});
test("splash: custom name replaces title and default logo", () => {
    const r = splash({ productName: "Moja Poczta", isCustomName: true, logoUrl: null });
    assert.equal(r.doc.title, "Moja Poczta");
    assert.equal(r.logos.innerHTML, "");
    assert.equal(r.children[0].textContent, "Moja Poczta");
});
test("splash: custom logo is shown", () => {
    const r = splash({ productName: "Moja Poczta", isCustomName: true, logoUrl: "api/branding/logo?v=2" });
    assert.equal(r.children[0].tag, "img");
    assert.equal(r.children[0].src, "api/branding/logo?v=2");
});
