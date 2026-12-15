import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import {
    previewIsDark, previewFrameClasses, previewMetaScheme, darkModeForced,
} from "../src/components/utils/previewColorScheme.ts";

test("preview darkness follows the UI except for light and dark", () => {
    assert.equal(previewIsDark("auto", true), true);
    assert.equal(previewIsDark("auto", false), false);
    assert.equal(previewIsDark("auto-force", true), true);
    assert.equal(previewIsDark("light", true), false);
    assert.equal(previewIsDark("dark", false), true);
});

test("frame classes: auto keeps the global switch, force and dark invert regardless", () => {
    const c = (auto: boolean, inv: boolean, all: boolean) => ({ "preview-auto": auto, "preview-force-invert": inv, "preview-force-all": all });
    assert.deepEqual(previewFrameClasses("auto", true), c(true, false, false));
    assert.deepEqual(previewFrameClasses("auto-force", true), c(false, true, true));
    assert.deepEqual(previewFrameClasses("auto-force", false), c(false, false, false));
    assert.deepEqual(previewFrameClasses("auto-force-light", true), c(false, false, false));
    assert.deepEqual(previewFrameClasses("light", true), c(false, false, false));
    assert.deepEqual(previewFrameClasses("dark", false), c(false, true, false));
});

test("force light is light in both themes; forced dark is rendered light and inverted", () => {
    assert.equal(previewIsDark("auto-force-light", true), false);
    assert.equal(previewMetaScheme("auto-force-light", true), "light");
    assert.equal(previewMetaScheme("auto-force", true), "light");
    assert.equal(previewMetaScheme("auto", true), "dark light");
    assert.equal(previewMetaScheme("auto", false), "light dark");
    assert.equal(darkModeForced("auto-force", true, true), true);
    assert.equal(darkModeForced("auto-force-light", true, false), false);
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
