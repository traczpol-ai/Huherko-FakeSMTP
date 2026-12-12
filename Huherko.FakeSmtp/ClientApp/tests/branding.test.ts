import test from "node:test";
import assert from "node:assert/strict";
import { applyBranding, branding, defaultProductName, documentTitleFor } from "../src/branding.ts";

test("empty or blank names fall back to the default product name", () => {
    assert.equal(documentTitleFor(undefined), defaultProductName);
    assert.equal(documentTitleFor("   "), defaultProductName);
    assert.equal(documentTitleFor("  Acme Mail  "), "Acme Mail");
});

test("applying a custom branding changes name and logo, resetting restores the defaults", () => {
    applyBranding({ productName: "Acme Mail", isCustomName: true, logoUrl: "api/branding/logo?v=1" });
    assert.equal(branding.productName, "Acme Mail");
    assert.equal(branding.isCustomName, true);
    assert.equal(branding.logoUrl, "api/branding/logo?v=1");

    applyBranding({ productName: "Huherko FakeSMTP", isCustomName: false, logoUrl: null });
    assert.equal(branding.productName, defaultProductName);
    assert.equal(branding.isCustomName, false);
    assert.equal(branding.logoUrl, null);
});

test("branding never touches the upstream attribution", () => {
    applyBranding({ productName: "Acme Mail", isCustomName: true });
    assert.equal(branding.upstreamName, "smtp4dev");
    assert.equal(branding.upstreamLicense, "BSD 3-Clause");
    applyBranding(null);
});
