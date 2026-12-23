/**
 * Completeness report of the wiki: node scripts/wiki-report.ts [file.md]. It counts what the program has (read from the code)
 * and what the articles describe. The tests fail on gaps; this shows the whole picture.
 */
import { writeFileSync } from "node:fs";
import { categories } from "../src/wiki/catalog.ts";
import * as facts from "./wikiFacts.ts";

const articles = facts.loadArticles();
const spans = new Map(articles.map(a => [a.slug, new Set(facts.codeSpans(a.text))]));
const status = { "verified": "verified by automated tests", "partly-verified": "partly verified", "not-verified": "not verified", "deprecated": "deprecated", "": "reference text, compared with the code" };
const REQUIRED = ["Step by step", "Options and defaults", "Example", "Problems and fixes", "Limitations", "Security"];
const missingSections = (text: string) => REQUIRED.filter(s => !new RegExp(`^## ${s}$`, "m").test(text));
const incomplete = articles.filter(a => a.where && missingSections(a.text).length);

const has = (slugs: string[], test: (span: string) => boolean) => slugs.some(s => [...(spans.get(s) ?? [])].some(test));
const settings = facts.settings();
const args = facts.commandLine();
const endpoints = facts.endpoints();
const actions = facts.auditActions();
const properties = facts.msiProperties();
const features = facts.features();
const described = facts.describedEndpoints(articles);
const articlesOf = (e: facts.Endpoint) => articles.filter(a => described.some(d => d.slug === a.slug && d.key === `${e.method} ${facts.normalPath(e.path)}`));
const covered = {
    "Functions (inventory `tools/qa/features.py`)": [features.length, features.filter(f => articles.some(a => a.features.includes(f.id))).length],
    "Settings": [settings.length, settings.filter(s => has(["server-settings", "other-settings"], x => x === s.name)).length],
    "Command-line arguments": [args.length, args.filter(a => has(["command-line", "server-settings", "other-settings"], x => x.replace(/[=+].*$/, "") === "--" + a.name)).length],
    "API operations": [endpoints.length, endpoints.filter(e => articlesOf(e).length).length],
    "Audit events": [actions.length, actions.filter(a => has(["audit-log"], x => x === a)).length],
    "MSI properties": [properties.length, properties.filter(p => has(["msi-reference"], x => x === p)).length],
};
const undocumented = features.filter(f => !articles.some(a => a.features.includes(f.id)));
const cell = (text: string) => text.replace(/[\\|]/g, "\\$&");

const lines = [
    "# Completeness of the Wiki", "",
    `Articles: **${articles.length}** in ${categories.length} categories. Articles about one function (with all six sections): **${articles.filter(a => a.where).length}**. Incomplete articles: **${incomplete.length}**.`, "",
    "| What the program has | Found in the code | Documented | Missing |", "| --- | --- | --- | --- |",
    ...Object.entries(covered).map(([name, [all, done]]) => `| ${name} | ${all} | ${done} | ${all - done} |`), "",
    undocumented.length ? "Functions without an article: " + undocumented.map(f => f.id).join(", ") : "No function of the inventory is without an article.", "",
    incomplete.length ? "Incomplete articles: " + incomplete.map(a => `${a.slug} (${missingSections(a.text).join(", ")})`).join("; ") : "No article about a function is incomplete.", "",
    "## Articles with a restricted verification", "",
    "| Article | Status | What is not verified |", "| --- | --- | --- |",
    ...articles.filter(a => a.statusNote).map(a => `| ${a.title} | ${status[a.status]} | ${cell(a.statusNote)} |`), "",
    "## Functions", "",
    "| Function | Module | Wiki article | Completeness | Verification status |", "| --- | --- | --- | --- | --- |",
    ...features.map(f => {
        const about = articles.filter(a => a.features.includes(f.id)).sort((a, b) => Number(!!b.where) - Number(!!a.where));
        const main = about[0];
        return `| ${cell(f.name)} (\`${f.id}\`) | ${cell(f.area)} | ${about.map(a => a.title).join(", ") || "none"} | ${!main ? "missing" : main.where && missingSections(main.text).length ? "incomplete" : "complete"} | ${main ? status[main.status] : "-"} |`;
    }), "",
    "## API operations", "",
    "| Operation | Module | Wiki article | Completeness | Verification status |", "| --- | --- | --- | --- | --- |",
    ...endpoints.map(e => {
        const about = articlesOf(e);
        return `| \`${e.method} ${e.path}\` | ${/^\/api\/(?:admin\/)?([\w-]+)/i.exec(e.path)?.[1] ?? "API"} | ${about.map(a => a.title).join(", ") || "none"} | ${about.length ? "complete" : "missing"} | compared with the OpenAPI document |`;
    }), "",
];
const report = lines.join("\n");
if (process.argv[2]) { writeFileSync(process.argv[2], report); console.log(lines.slice(2, 14).join("\n")); } else { console.log(report); }
