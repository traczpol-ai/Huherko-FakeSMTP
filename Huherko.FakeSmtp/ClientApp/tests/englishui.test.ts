import test from "node:test";
import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

// The interface is English only. Comments may be Polish, so they are removed before the check.
const polish = /[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]|(?<![\w-])(zapisan[aeoy]|zmiany|pokazano|najnowszych|programie|licencja|uruchomion[aeoy]|anuluj|zapisz|usu[nń]|dodaj|wybierz|zamknij|szukaj|wiadomo[sś]ci|nie|jest|brak|oraz|wszystkie)(?![\w-])/i;

export function withoutComments(source: string, isVue: boolean): string {
    const blank = (m: string) => m.replace(/[^\n]/g, "");
    if (isVue) source = source.replace(/<!--[\s\S]*?-->/g, blank);
    return source.replace(/"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|(\/\/[^\n]*|\/\*[\s\S]*?\*\/)/g,
        (m, comment) => comment === undefined ? m : blank(m));
}

test("the check finds Polish text and ignores comments", () => {
    assert.match(withoutComments('const a = "Zmiany zapisane."; // ok', false), polish);
    assert.doesNotMatch(withoutComments('const a = "https://x"; // Zmiany zapisane', false), polish);
    assert.doesNotMatch(withoutComments("<!-- Zapisz -->\n<b>Save</b>", true), polish);
});

test("the web panel has no Polish texts", () => {
    const src = fileURLToPath(new URL("../src/", import.meta.url));
    const found: string[] = [];
    for (const file of readdirSync(src, { recursive: true }) as string[]) {
        if (!/\.(vue|ts|js)$/.test(file)) continue;
        withoutComments(readFileSync(src + file, "utf8"), file.endsWith(".vue")).split("\n").forEach((line, i) => {
            if (polish.test(line)) found.push(`${file}:${i + 1}: ${line.trim().slice(0, 160)}`);
        });
    }
    assert.deepEqual(found, []);
});
