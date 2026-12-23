/** The copy of the wiki for the Wiki tab on GitHub (scripts/wiki-export.ts). */
import test from "node:test";
import assert from "node:assert/strict";
import { exportWiki, githubAnchor } from "../scripts/wiki-export.ts";
import { exists, loadArticles, read } from "../scripts/wikiFacts.ts";

const articles = loadArticles();
const pages = exportWiki(articles, read("CHANGELOG.md"));
const withoutCode = (text: string) => text.replace(/^```[\s\S]*?^```/gm, "").replace(/`[^`\n]+`/g, "x");

test("every article becomes a page and is in the side bar and on the start page", () => {
    assert.equal(pages.size, articles.length + 3);
    for (const a of articles) {
        for (const page of ["Home.md", "_Sidebar.md"]) { assert.ok(pages.get(page)!.includes(`[${a.title}](`), `${page}: ${a.title}`); }
    }
});

test("every link of the GitHub Wiki leads to a page, a heading, a picture or a file", () => {
    const bad: string[] = [];
    for (const [name, text] of pages) {
        for (const m of withoutCode(text).matchAll(/\]\(([^)\s]+)\)/g)) {
            const url = m[1];
            const file = /^https:\/\/github\.com\/traczpol-ai\/huherko-fakesmtp\/(?:blob|tree)\/master\/(.+)$/.exec(url);
            if (file) { if (!exists(file[1])) { bad.push(`${name}: ${url}`); } continue; }
            if (url.startsWith("https://")) { continue; }
            if (url.startsWith("images/")) { if (!exists("Huherko.FakeSmtp/ClientApp/public/wiki/" + url.slice(7))) { bad.push(`${name}: ${url}`); } continue; }
            const [page, anchor] = url.split("#");
            const target = pages.get(page + ".md");
            const headings = [...(target ?? "").matchAll(/^#{1,6} (.*)$/gm)].map(h => githubAnchor(h[1].replace(/&lt;/g, "<").replace(/\[([^\]]*)\]\([^)]*\)/g, "$1").replace(/[`*]/g, "")));
            if (!target || (anchor && !headings.includes(anchor.replace(/-\d+$/, "")) && !headings.includes(anchor))) { bad.push(`${name}: ${url}`); }
        }
    }
    assert.deepEqual(bad, []);
});

test("nothing of the internal notation is left and no text disappears as HTML", () => {
    for (const [name, text] of pages) {
        const prose = withoutCode(text);
        assert.ok(!/\]\((wiki:|#\/|\/api)/.test(prose), name);
        if (name !== "_Sidebar.md") { assert.ok(!/<[a-z/!]/i.test(prose), `${name}: ${/<[a-z/!].{0,40}/i.exec(prose)?.[0]}`); }
    }
});

test("every row of a table has as many cells as its heading", () => {
    const bad: string[] = [];
    for (const [name, text] of pages) {
        if (name === "Change-history.md") { continue; }
        const lines = text.replace(/^```[\s\S]*?^```/gm, "").split("\n");
        const cells = (line: string) => line.split(/(?<!\\)\|/).length;
        lines.forEach((line, i) => { if (/^\|[\s:|-]+\|$/.test(line)) { for (let j = i + 1; lines[j]?.startsWith("|"); j++) { if (cells(lines[j]) !== cells(line)) { bad.push(`${name}: ${lines[j].slice(0, 80)}`); } } } });
    }
    assert.deepEqual(bad, []);
});
