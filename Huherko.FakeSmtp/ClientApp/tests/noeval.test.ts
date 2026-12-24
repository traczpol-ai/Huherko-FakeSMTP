import test from "node:test";
import assert from "node:assert/strict";
import { readdirSync, readFileSync, existsSync } from "node:fs";
import { fileURLToPath } from "node:url";
import AjvShim from "../src/workers/ajvNoEval.js";

// The shim takes the same arguments as the real Ajv and ignores them.
const Ajv = AjvShim as any;

test("Ajv shim never compiles code", () => {
    const validate = new Ajv({ strict: true }).compile({ type: "object" });
    assert.equal(validate({}), true);
    assert.equal(validate.errors, null);
});

test("built validation worker contains no eval or Function constructor", () => {
    const dir = fileURLToPath(new URL("../../wwwroot/assets/", import.meta.url));
    if (!existsSync(dir)) return; // client not built
    const files = readdirSync(dir).filter(f => /^htmlValidationWorker-.*\.js$/.test(f));
    for (const f of files) {
        const code = readFileSync(dir + f, "utf8");
        assert.doesNotMatch(code, /\beval\s*\(|\bnew Function\s*\(|[^.\w]Function\s*\(/, f);
    }
});
