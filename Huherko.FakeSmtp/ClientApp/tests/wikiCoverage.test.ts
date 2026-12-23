/**
 * Compares the wiki with the program. A new setting, argument, endpoint, audit event, screen or function without
 * documentation fails here, and so does an article about something that no longer exists.
 */
import test from "node:test";
import assert from "node:assert/strict";
import * as facts from "../scripts/wikiFacts.ts";
import { categories } from "../src/wiki/catalog.ts";
import { renderMarkdown } from "../src/wiki/markdown.ts";
import { legacyPages } from "../src/wiki/legacy.ts";
import { settingsHelpArticles } from "../src/components/utils/helpArticles.ts";
import { settingsNavGroups, settingsTabLabels, tabGroups, tabLabels } from "../src/components/utils/tabGroups.ts";

const articles = facts.loadArticles();
const bySlug = new Map(articles.map(a => [a.slug, a]));
const headings = new Map(articles.map(a => [a.slug, new Set(renderMarkdown(a.text).headings.map(h => h.id))]));
const text = (slug: string) => { assert.ok(bySlug.has(slug), `article ${slug}`); return bySlug.get(slug)!.text; };
const none = (list: string[], what: string) => assert.deepEqual([...new Set(list)], [], what);
/** Text without code, in which examples of links may stand. */
const prose = (markdown: string) => markdown.replace(/^```[\s\S]*?^```/gm, "").replace(/`[^`\n]+`/g, "``");

function targetProblem(target: string): string {
    const [slug, section] = target.split("#");
    if (!slug) { return ""; }
    if (!bySlug.has(slug)) { return "unknown article"; }
    return section && !headings.get(slug)!.has(section) ? "unknown section" : "";
}

test("every category has articles and every article is long enough to be useful", () => {
    none(categories.filter(c => !articles.some(a => a.category === c.id)).map(c => c.id), "empty categories");
    none(articles.filter(a => a.slug !== "changelog" && a.text.length < 400).map(a => a.slug), "almost empty articles");
    none(articles.filter(a => /\b(TODO|TBD|FIXME|lorem ipsum|coming soon)\b/i.test(a.text)).map(a => a.slug), "placeholders");
});

test("links, sections and related articles exist", () => {
    const bad: string[] = [];
    for (const a of articles) {
        for (const m of prose(a.text).matchAll(/\]\(wiki:([^)]*)\)/g)) { if (targetProblem(m[1])) { bad.push(`${a.slug}: ${m[1]}: ${targetProblem(m[1])}`); } }
        for (const r of a.related) { if (!bySlug.has(r) || r === a.slug) { bad.push(`${a.slug}: related ${r}`); } }
    }
    none(bad, "broken links");
});

test("every link and picture passes the allow-list of the renderer", () => {
    const bad: string[] = [];
    for (const a of articles) {
        const source = prose(a.text);
        const links = [...source.matchAll(/(!?)\[((?:[^\]])*)\]\(([^)\s]+)\)/g)];
        for (const [all, image] of links) {
            if (!renderMarkdown(all).html.includes(image ? "<img" : "<a ")) { bad.push(`${a.slug}: ${all}`); }
        }
    }
    none(bad, "links that are not shown");
});

test("links to screens lead to a route of the panel", () => {
    const routes = [...facts.read("Huherko.FakeSmtp/ClientApp/src/router.ts").matchAll(/path: '([^']+)'/g)].map(m => new RegExp("^" + m[1].replace(/\/:\w+\?/g, "(/[^/]+)?").replace(/:\w+/g, "[^/]+") + "$"));
    const bad: string[] = [];
    for (const a of articles) {
        for (const m of prose(a.text).matchAll(/\]\(#(\/[^)?]*)/g)) { if (!routes.some(r => r.test(m[1]))) { bad.push(`${a.slug}: #${m[1]}`); } }
    }
    none(bad, "unknown screens");
});

test("pictures exist and have a description", () => {
    const used = articles.flatMap(a => [...prose(a.text).matchAll(/!\[[^\]]*\]\((wiki\/[\w-]+\.png)\)/g)].map(m => m[1]));
    none(used.filter(p => !facts.exists("Huherko.FakeSmtp/ClientApp/public/" + p)), "missing pictures");
    none(articles.filter(a => /!\[\s*\]\(/.test(prose(a.text))).map(a => a.slug), "pictures without a description");
});

test("sections are not empty", () => {
    const bad: string[] = [];
    for (const a of articles) {
        const blocks = a.text.replace(/^```[\s\S]*?^```/gm, "code").split(/^(?=#{1,4} )/m);
        blocks.forEach((b, i) => {
            const level = /^#+/.exec(b)?.[0].length ?? 0;
            const deeper = (/^#+/.exec(blocks[i + 1] ?? "")?.[0].length ?? 0) > level;
            if (level && !deeper && !b.split("\n").slice(1).join("").trim()) { bad.push(`${a.slug}: ${b.trim()}`); }
        });
    }
    none(bad, "empty sections");
});

const REQUIRED = ["step-by-step", "options-and-defaults", "example", "problems-and-fixes", "limitations", "security"];

test("an article about a function is complete", () => {
    const functions = articles.filter(a => a.where);
    assert.ok(functions.length > 40, String(functions.length));
    const bad: string[] = [];
    for (const a of functions) {
        for (const id of REQUIRED) { if (!headings.get(a.slug)!.has(id)) { bad.push(`${a.slug}: section ${id}`); } }
        for (const key of ["access", "requires", "status"] as const) { if (!a[key]) { bad.push(`${a.slug}: ${key}`); } }
        if (a.status !== "verified" && !a.statusNote) { bad.push(`${a.slug}: statusNote says what is not verified`); }
        if (!a.features.length) { bad.push(`${a.slug}: features`); }
        if (!a.related.length) { bad.push(`${a.slug}: related`); }
    }
    none(bad, "incomplete articles");
});

test("every function of the inventory has an article and no article names an unknown one", () => {
    const ids = facts.features().map(f => f.id);
    assert.ok(ids.length > 200, String(ids.length));
    const used = articles.flatMap(a => a.features);
    none(ids.filter(id => !used.includes(id)), "functions without an article");
    none(used.filter(id => !ids.includes(id)), "unknown functions");
});

/** Rows "| `Name` | default | ..." of the articles about settings. */
const settingRows = ["server-settings", "other-settings"].flatMap(slug => facts.tableRows(text(slug)))
    .flatMap(cells => facts.codeSpans(cells[0] ?? "").map(name => ({ name, cells })));

test("every setting of the program is documented with its default", () => {
    const list = facts.settings();
    assert.ok(list.length > 80, String(list.length));
    const bad: string[] = [];
    for (const s of list) {
        const rows = settingRows.filter(r => r.name === s.name);
        if (!rows.length) { bad.push(`${s.section}:${s.name} is not documented`); continue; }
        // Old options have no default of their own any more; the articles say so in the row.
        if (s.fallback === null || rows.some(r => /deprecated|ignored/.test(r.cells.join(" ")))) { continue; }
        const shown = rows.map(r => (r.cells[1] ?? "").replace(/`/g, ""));
        const wanted = s.fallback === "" ? /^(empty|none|recommended rules)/ : null;
        if (!shown.some(v => wanted ? wanted.test(v) : v.split(" ")[0].toLowerCase() === s.fallback!.toLowerCase())) { bad.push(`${s.section}:${s.name}: default "${s.fallback}", the wiki says "${shown.join(", ")}"`); }
    }
    none(bad, "settings");
});

test("no article describes a setting that does not exist", () => {
    const known = new Set(facts.settings().map(s => s.name));
    none(settingRows.map(r => r.name).filter(n => /^[A-Z]\w+$/.test(n) && !known.has(n)), "unknown settings");
});

test("every command-line argument is documented and no unknown one is used", () => {
    const list = facts.commandLine();
    assert.ok(list.length > 70, String(list.length));
    const described = new Set([...["command-line", "server-settings", "other-settings"].flatMap(slug => [...text(slug).matchAll(/`--([\w-]+)/g)].map(m => m[1]))]);
    none(list.filter(a => !described.has(a.name)).map(a => "--" + a.name), "arguments without documentation");
    const known = new Set(list.map(a => a.name));
    const bad: string[] = [];
    for (const slug of ["command-line", "server-settings", "other-settings"]) {
        for (const m of text(slug).matchAll(/--([a-z][\w-]*)(=?)/gi)) {
            const name = m[1].replace(/-$/, "");
            if (!known.has(name) && !["name", "SMTPPort"].includes(name)) { bad.push(`${slug}: --${m[1]}`); }
        }
    }
    // Examples: every line that starts the program.
    for (const a of articles) {
        for (const written of facts.codeBlocks(a.text).flatMap(b => b.code.replace(/[\\`]\n\s*/g, " ").split("\n"))) {
            // With "dotnet run" the arguments of the program stand after " -- ".
            const line = /^dotnet /.test(written) ? "Huherko.FakeSmtp " + (written.split(" -- ")[1] ?? "") : written;
            if (!/(?:^|[\s/\\."])Huherko\.FakeSmtp(?:\.exe|\.dll)?"? /.test(line)) { continue; }
            for (const m of line.matchAll(/ --([a-zA-Z][\w-]*?)(?=[-+]?(?:[=\s]|$))/g)) { if (!known.has(m[1])) { bad.push(`${a.slug}: ${line.trim()}`); } }
        }
    }
    none(bad, "unknown arguments");
});

/** "`GET /api/x`" in the text or a table row with the method and the path in two cells. */
function describedEndpoints(): { slug: string; key: string }[] {
    const out: { slug: string; key: string }[] = [];
    for (const a of articles.filter(x => x.category === "api")) {
        for (const span of facts.codeSpans(a.text)) {
            const m = /^(GET|POST|PUT|DELETE|PATCH) (\/?\S+)$/.exec(span);
            if (m) { out.push({ slug: a.slug, key: `${m[1]} ${facts.normalPath(m[2].replace(/^\/?/, "/"))}` }); }
        }
        for (const cells of facts.tableRows(a.text)) {
            const methods = (cells[0] ?? "").replace(/`/g, "").split(/,\s*/);
            const path = facts.codeSpans(cells[1] ?? "")[0];
            if (methods.every(m => /^(GET|POST|PUT|DELETE|PATCH)$/.test(m)) && path) { methods.forEach(m => out.push({ slug: a.slug, key: `${m} ${facts.normalPath(path.replace(/^\/?/, "/"))}` })); }
        }
    }
    return out;
}

test("every API endpoint is documented and every documented endpoint exists", () => {
    const real = facts.endpoints().map(e => `${e.method} ${facts.normalPath(e.path)}`);
    assert.ok(real.length > 150, String(real.length));
    const described = describedEndpoints();
    none(real.filter(k => !described.some(d => d.key === k)), "endpoints without documentation");
    const others = facts.pages.map(e => `${e.method} ${e.path}`);
    none(described.filter(d => d.key.includes(" /api/") && !real.includes(d.key) && !others.includes(d.key)).map(d => `${d.slug}: ${d.key}`), "unknown endpoints");
});

test("every audit event is documented and every documented event exists", () => {
    const real = facts.auditActions();
    assert.ok(real.length > 80, String(real.length));
    const spans = facts.codeSpans(text("audit-log"));
    none(real.filter(a => !spans.includes(a)), "events without documentation");
    none(spans.filter(s => /^[a-z_]+(\.[a-z_]+)+$/.test(s) && !real.includes(s)), "unknown events");
});

test("every screen, Settings tab and help link leads to an article", () => {
    const tabs = settingsNavGroups.flatMap(g => g.tabs);
    none(tabs.filter(t => !settingsHelpArticles[t]), "Settings tabs without help");
    none(Object.keys(settingsHelpArticles).filter(t => !tabs.includes(t)), "help for unknown tabs");
    const links = [...facts.helpLinks(), ...Object.values(settingsHelpArticles).map(l => ({ file: "helpArticles.ts", article: l.article, section: l.section ?? "" }))];
    assert.ok(links.length > 30, String(links.length));
    none(links.map(l => ({ l, problem: targetProblem(l.article + (l.section ? "#" + l.section : "")) })).filter(x => x.problem).map(x => `${x.l.file}: ${x.l.article}#${x.l.section}: ${x.problem}`), "help links");
    none(tabGroups.flatMap(g => g.tabs).map(t => tabLabels[t]).filter(label => !text("screen-overview").includes(`[${label}]`)), "tabs missing in The screen at a glance");
    none(tabs.map(t => settingsTabLabels[t]).filter(label => !text("settings-dialog").includes(label)), "tabs missing in the article about Settings");
});

test("every MSI property and every script function is documented", () => {
    const properties = facts.msiProperties();
    assert.ok(properties.length > 20, String(properties.length));
    const spans = facts.codeSpans(text("msi-reference"));
    none(properties.filter(p => !spans.includes(p)), "MSI properties");
    none(facts.scriptFunctions().filter(f => !facts.codeSpans(text("smtp-expressions")).some(s => s.startsWith(f + "(")) && !new RegExp(`\\b${f}\\(`).test(text("smtp-expressions"))), "script functions");
});

test("JSON examples are valid and use only known settings", () => {
    const known: Record<string, Set<string>> = {};
    for (const s of facts.settings()) { (known[s.section] ??= new Set()).add(s.name); }
    const bad: string[] = [];
    let count = 0;
    for (const a of articles) {
        for (const block of facts.codeBlocks(a.text).filter(b => b.language === "json")) {
            count++;
            let value: any;
            try { value = facts.parseJsonWithComments(block.code); } catch (e) { bad.push(`${a.slug}: ${(e as Error).message}`); continue; }
            for (const [section, options] of Object.entries(known)) {
                for (const name of Object.keys(value?.[section] ?? {})) { if (!options.has(name)) { bad.push(`${a.slug}: ${section}:${name}`); } }
            }
        }
    }
    assert.ok(count > 10, String(count));
    none(bad, "JSON examples");
});

test("environment variables in examples name real settings", () => {
    const names = new Set(facts.settings().map(s => `${s.section}__${s.name}`.toLowerCase()));
    const bad: string[] = [];
    for (const a of articles) {
        for (const m of a.text.matchAll(/\b((?:Server|Relay|Client|Desktop)Options__\w+?)(?:__\w+)?(?=[=\s`"':]|$)/g)) { if (!names.has(m[1].toLowerCase())) { bad.push(`${a.slug}: ${m[1]}`); } }
    }
    none(bad, "environment variables");
});

test("the wiki is written in English; Polish words are only in the search keywords", () => {
    none(articles.filter(a => a.slug !== "write-wiki" && /[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]/.test([a.title, a.summary, a.where, a.access, a.requires, a.statusNote, a.text].join(" "))).map(a => a.slug), "articles with Polish letters");
});

test("examples contain no real secrets", () => {
    const secret = /fakesmtp_[A-Za-z0-9_-]{30,}|-----BEGIN [A-Z ]*PRIVATE KEY|gh[pousr]_[A-Za-z0-9]{30,}|eyJ[\w-]{20,}\.[\w-]{20,}/;
    none(articles.filter(a => secret.test(a.text)).map(a => a.slug), "secrets");
});

test("old addresses lead to existing articles and sections", () => {
    const bad: string[] = [];
    for (const [page, sections] of Object.entries(legacyPages)) {
        assert.ok(sections[""], page);
        for (const [section, target] of Object.entries(sections)) { if (targetProblem(target)) { bad.push(`${page}?section=${section} -> ${target}`); } }
    }
    none(bad, "old addresses");
});

test("the front matter status is honest: nothing is marked as verified and unverified at once", () => {
    none(articles.filter(a => a.status === "verified" && a.statusNote).map(a => a.slug), "verified with a note");
});
