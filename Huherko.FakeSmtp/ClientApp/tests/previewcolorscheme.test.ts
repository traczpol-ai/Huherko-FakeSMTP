import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import {
    previewIsDark, previewFrameClasses, previewFrameColorScheme, PREVIEW_COLOR_SCHEMES, darkModeForced, previewFrameBackground, previewDeviceForMessage, pinColorSchemeQueries,
} from "../src/components/utils/previewColorScheme.ts";

test("preview darkness follows the UI except for light and dark", () => {
    assert.equal(previewIsDark("auto", true), true);
    assert.equal(previewIsDark("auto", false), false);
    assert.equal(previewIsDark("light", true), false);
    assert.equal(previewIsDark("dark", false), true);
});

test("frame classes: Auto keeps the global switch, Dark inverts regardless, Light never", () => {
    assert.deepEqual(previewFrameClasses("auto", true), { "preview-auto": true, "preview-force-invert": false });
    assert.deepEqual(previewFrameClasses("light", true), { "preview-auto": false, "preview-force-invert": false });
    assert.deepEqual(previewFrameClasses("dark", false), { "preview-auto": false, "preview-force-invert": true });
});

test("Light and Dark set the colour scheme of the iframe, Auto leaves it to the UI; only three modes exist", () => {
    assert.equal(previewFrameColorScheme("auto"), undefined);
    assert.equal(previewFrameColorScheme("light"), "light");
    assert.equal(previewFrameColorScheme("dark"), "dark");
    assert.deepEqual(PREVIEW_COLOR_SCHEMES.map(s => s.value), ["auto", "light", "dark"]);
});

test("inversion is reported only for messages without their own dark mode", () => {
    assert.equal(darkModeForced("dark", false, false), true);
    assert.equal(darkModeForced("dark", false, true), false);
    assert.equal(darkModeForced("auto", true, false), false);
    assert.equal(darkModeForced("light", true, false), false);
});

test("stylesheet: light never inverts, the old rule is limited to auto, the Cream/White theme rules stay", () => {
    const css = readFileSync(new URL("../src/css/site.css", import.meta.url), "utf8");
    assert.match(css, /\.htmlview\.preview-auto:not\(\.supports-dark-mode\)/);
    assert.match(css, /\.htmlview\.preview-force-invert:not\(\.supports-dark-mode\)[^{]*\{\s*filter: invert\(\);/);
    assert.match(css, /html:not\(\.dark\):not\(\.theme-white\)/);
});

test("the selection is stored in the client settings and kept between messages", () => {
    const vue = readFileSync(new URL("../src/components/messageviewhtml.vue", import.meta.url), "utf8");
    assert.match(vue, /updateClientSettings\(\{ previewColorScheme: value \}\)/);
    assert.match(vue, /getStoredSettings\(\)\?\.previewColorScheme/);
    assert.doesNotMatch(vue, /previewColorSchemeMessageId/);
});

test("the splitter stays above table content so it can be grabbed along its whole length", () => {
    const css = readFileSync(new URL("../src/css/site.css", import.meta.url), "utf8");
    assert.match(css, /splitpanes__splitter\s*\{\s*position: relative;\s*z-index: 20;/);
});

test("Light paints an opaque white frame in any UI theme, Dark inverts a white frame, Auto stays transparent", () => {
    assert.equal(previewFrameBackground("light", false), "#fff");
    assert.equal(previewFrameBackground("light", true), "#fff");
    assert.equal(previewFrameBackground("dark", false), "#fff");
    assert.equal(previewFrameBackground("dark", true), undefined);
    assert.equal(previewFrameBackground("auto", false), undefined);
});

test("the frame style is a computed value of the selected scheme, so the dropdown works without a reload", () => {
    const vue = readFileSync(new URL("../src/components/messageviewhtml.vue", import.meta.url), "utf8");
    assert.match(vue, /previewFrameBackground\(this\.selectedPreviewColorScheme, this\.emailSupportsDarkMode\)/);
    assert.match(vue, /@Watch\("selectedPreviewColorScheme"\)/);
});

test("device: kept after a refresh and for the same message, Normal for any other message", () => {
    const names = ["Normal", "Google Pixel 8 (412×915)"];
    assert.equal(previewDeviceForMessage("Google Pixel 8 (412×915)", names, undefined, "m1"), "Google Pixel 8 (412×915)");
    assert.equal(previewDeviceForMessage("Google Pixel 8 (412×915)", names, "m1", "m1"), "Google Pixel 8 (412×915)");
    assert.equal(previewDeviceForMessage("Google Pixel 8 (412×915)", names, "m1", "m2"), "Normal");
    assert.equal(previewDeviceForMessage("Removed device", names, undefined, "m1"), "Normal");
    assert.equal(previewDeviceForMessage(undefined, names, undefined, "m1"), "Normal");
    assert.equal(previewDeviceForMessage("Google Pixel 8 (412×915)", names, "m1", "m2", true), "Google Pixel 8 (412×915)");
});

test("prefers-color-scheme queries of the message are pinned to the shown scheme", () => {
    const css = "@media (prefers-color-scheme: dark) { a { color: #fff } } @media screen and ( prefers-color-scheme : light ) { a { color: #000 } }";
    const light = pinColorSchemeQueries(css, false);
    assert.match(light, /@media \(prefers-color-scheme: no-preference\)/);
    assert.match(light, /screen and \(min-width: 0px\)/);
    const dark = pinColorSchemeQueries(css, true);
    assert.match(dark, /@media \(min-width: 0px\)/);
    assert.match(dark, /screen and \(prefers-color-scheme: no-preference\)/);
    assert.equal(pinColorSchemeQueries("a{color:red}", true), "a{color:red}");
});
