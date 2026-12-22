import { test } from "node:test";
import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

// S11-019: vue-facing-decorator builds the defaults of a component from one sample object. A function in a class field
// (debounce(() => this.refresh()), buttonClick = () => ...) keeps that object as "this", so it never touches the component.
const root = join(dirname(fileURLToPath(import.meta.url)), "..", "src");
const files = (readdirSync(root, { recursive: true }) as string[]).filter((f) => f.endsWith(".vue"));

export function fieldsWithBoundThis(source: string): string[] {
    const found: string[] = [];
    const lines = source.split(/\r?\n/);
    lines.forEach((line, i) => {
        const field = /^ {4,8}(?:(?:private|public|protected|readonly)\s+)*(\w+)\s*(?::[^=]+)?=\s*(.*)$/.exec(line);
        if (!field || !/=>|function/.test(field[2])) return;
        const indent = /^ */.exec(line)![0];
        let body = line;
        if (!/;\s*$/.test(line)) {
            for (let j = i + 1; j < lines.length; j++) {
                body += "\n" + lines[j];
                if (lines[j].startsWith(indent) && /^[})\]]/.test(lines[j].slice(indent.length))) break;
            }
        }
        if (/\bthis\./.test(body)) found.push(field[1]);
    });
    return found;
}

test("the check recognises both forms that broke the panel", () => {
    assert.deepEqual(fieldsWithBoundThis("        search = debounce(() => this.refresh(false), 200);"), ["search"]);
    assert.deepEqual(fieldsWithBoundThis("        click = () => {\n            if (this.connection) {\n            }\n        }"), ["click"]);
    assert.deepEqual(fieldsWithBoundThis("        click() {\n            this.x = () => this.y;\n        }"), []);
});

test("no component keeps a function with its own 'this' in a class field", () => {
    assert.ok(files.length > 20, `only ${files.length} components found`);
    const bad = files.flatMap((f) => fieldsWithBoundThis(readFileSync(join(root, f), "utf8")).map((n) => `${f}: ${n}`));
    assert.deepEqual(bad, []);
});
