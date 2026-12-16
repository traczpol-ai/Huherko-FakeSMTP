import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { compatibilityCheckRefusal, maxBracketDepth, MAX_NESTING_DEPTH } from "../src/workers/compatibilityGuard.ts";

test("normal CSS passes the guard", () => {
    const css = "<style>a:not(.b):is(.c, .d) > p:nth-child(2n+1){color:rgb(1,2,3)}</style>";
    assert.equal(compatibilityCheckRefusal(css), null);
    assert.equal(maxBracketDepth("a(b(c))d(e)"), 2);
});

test("deeply nested selectors are refused before they reach the parser", () => {
    const deep = "<style>" + "a:not(".repeat(20000) + "b" + ")".repeat(20000) + "{}</style>";
    assert.ok(compatibilityCheckRefusal(deep));
    assert.equal(compatibilityCheckRefusal("(".repeat(MAX_NESTING_DEPTH) + ")".repeat(MAX_NESTING_DEPTH)), null);
    assert.ok(compatibilityCheckRefusal("(".repeat(MAX_NESTING_DEPTH + 1)));
});

test("css-what is pinned to a version without the known advisories", () => {
    const pkg = JSON.parse(readFileSync(new URL("../package.json", import.meta.url), "utf8"));
    assert.equal(pkg.overrides?.["css-what"], "^8.1.0");
    const lock = JSON.parse(readFileSync(new URL("../package-lock.json", import.meta.url), "utf8"));
    const v = lock.packages["node_modules/css-what"].version as string;
    assert.ok(Number(v.split(".")[0]) >= 8 && v !== "8.0.0", "css-what " + v);
});

test("the worker calls the guard before the parser", () => {
    const src = readFileSync(new URL("../src/workers/htmlCompatibilityWorker.ts", import.meta.url), "utf8");
    assert.ok(src.indexOf("compatibilityCheckRefusal(html)") > 0 && src.indexOf("compatibilityCheckRefusal(html)") < src.indexOf("doIUseEmail(html"));
});
