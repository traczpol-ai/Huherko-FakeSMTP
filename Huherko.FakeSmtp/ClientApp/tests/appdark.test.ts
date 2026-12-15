import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

test("no component writes the vueuse colour-scheme storage", () => {
    for (const f of ["../src/components/home/home.vue", "../src/components/messageview.vue"]) {
        const src = readFileSync(new URL(f, import.meta.url), "utf8");
        assert.ok(!src.includes("@vueuse/components"), f + " must not use vueuse UseDark");
    }
});
