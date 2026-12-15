import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import {
    previewIsDark, previewFrameClasses, darkModeForced,
} from "../src/components/utils/previewColorScheme.ts";

test("preview darkness follows the UI except for light and dark", () => {
    assert.equal(previewIsDark("auto", true), true);
    assert.equal(previewIsDark("auto", false), false);
    assert.equal(previewIsDark("auto-force", true), true);
    assert.equal(previewIsDark("light", true), false);
    assert.equal(previewIsDark("dark", false), true);
});

test("frame classes: auto keeps the global switch, force and dark invert regardless", () => {
    assert.deepEqual(previewFrameClasses("auto", true), { "preview-auto": true, "preview-force-invert": false });
    assert.deepEqual(previewFrameClasses("auto-force", true), { "preview-auto": false, "preview-force-invert": true });
    assert.deepEqual(previewFrameClasses("auto-force", false), { "preview-auto": false, "preview-force-invert": false });
    assert.deepEqual(previewFrameClasses("light", true), { "preview-auto": false, "preview-force-invert": false });
    assert.deepEqual(previewFrameClasses("dark", false), { "preview-auto": false, "preview-force-invert": true });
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
    assert.match(css, /\.htmlview\.preview-force-invert:not\(\.supports-dark-mode\)\s*\{\s*filter: invert\(\);/);
    assert.match(css, /html:not\(\.dark\):not\(\.theme-white\)/);
});

test("the selection is scoped to its message in the component", () => {
    const vue = readFileSync(new URL("../src/components/messageviewhtml.vue", import.meta.url), "utf8");
    assert.match(vue, /previewColorSchemeMessageId === \(this\.message\?\.id \?\? null\) \? this\.previewColorScheme : "auto"/);
    assert.doesNotMatch(vue, /localStorage\.(get|set)Item\([^)]*[Pp]review[Cc]olor/);
});
