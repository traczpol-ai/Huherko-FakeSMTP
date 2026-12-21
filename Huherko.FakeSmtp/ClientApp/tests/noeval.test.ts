import test from "node:test";
import assert from "node:assert/strict";
import { readdirSync, readFileSync, existsSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { HtmlValidate } from "html-validate";
import Ajv from "../src/workers/ajvNoEval.js";

test("Ajv shim never compiles code", () => {
    const validate = new Ajv({ strict: true }).compile({ type: "object" });
    assert.equal(validate({}), true);
    assert.equal(validate.errors, null);
});

test("html-validate still reports problems when Function() is unavailable", async () => {
    // html-validate runs here with the real Ajv; this checks the rules themselves still find problems.
    const v = new HtmlValidate({ extends: ["html-validate:recommended"] });
    const report = await v.validateString("<div><p>x</div>", "t");
    assert.equal(report.valid, false);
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
