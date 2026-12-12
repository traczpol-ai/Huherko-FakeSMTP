import test from "node:test";
import assert from "node:assert/strict";
import { resolveBranding, defaultProductName, documentTitleFor } from "../src/brandingRules.ts";

test("empty or blank names fall back to the default product name", () => {
    assert.equal(documentTitleFor(undefined), defaultProductName);
    assert.equal(documentTitleFor("   "), defaultProductName);
    assert.equal(documentTitleFor("  Acme Mail  "), "Acme Mail");
});

test("a custom branding is resolved, missing or default data gives the defaults", () => {
    const custom = resolveBranding({ productName: "Acme Mail", isCustomName: true, logoUrl: "api/branding/logo?v=1" });
    assert.deepEqual(custom, { productName: "Acme Mail", isCustomName: true, logoUrl: "api/branding/logo?v=1" });

    const reset = { productName: defaultProductName, isCustomName: false, logoUrl: null };
    assert.deepEqual(resolveBranding({ productName: "Huherko FakeSMTP", isCustomName: true }), reset, "the default name is never shown as custom");
    assert.deepEqual(resolveBranding(null), reset);
    assert.deepEqual(resolveBranding({ productName: "  ", logoUrl: "" }), reset);
});
