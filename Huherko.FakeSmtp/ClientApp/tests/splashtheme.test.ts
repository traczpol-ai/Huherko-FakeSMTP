import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";

// The inline script in index.html runs before the app loads; it must honour the stored theme (no black flash on refresh).
const html = readFileSync(new URL("../index.html", import.meta.url), "utf8");
const script = /<script type="text\/javascript">([\s\S]*?)<\/script>/.exec(html)![1];

function run(stored: object | null, systemDark: boolean): string[] {
    const classes = new Set<string>();
    const sandbox = {
        window: {
            localStorage: { getItem: () => (stored ? JSON.stringify(stored) : null) },
            matchMedia: () => ({ matches: systemDark }),
        },
        document: { documentElement: { classList: { add: (c: string) => classes.add(c) } } },
    };
    runInNewContext(script, sandbox);
    return [...classes].sort();
}

test("no stored settings, light system: no classes", () => assert.deepEqual(run(null, false), []));
test("no stored settings, dark system: dark", () => assert.deepEqual(run(null, true), ["dark"]));
test("light mode ignores dark system", () => assert.deepEqual(run({ darkMode: "light" }, true), []));
test("dark mode forces dark", () => assert.deepEqual(run({ darkMode: "dark" }, false), ["dark"]));
test("white theme is applied", () => assert.deepEqual(run({ darkMode: "light", lightTheme: "white" }, false), ["theme-white"]));
test("cream theme adds nothing", () => assert.deepEqual(run({ darkMode: "light", lightTheme: "cream" }, false), []));
