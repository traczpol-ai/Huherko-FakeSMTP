/**
 * Writes the wiki in the form of a GitHub Wiki: node scripts/wiki-export.ts <folder>. The articles in src/wiki/articles are
 * the only source; the workflow "Wiki" runs this and publishes the result in the Wiki tab of the repository.
 */
import { copyFileSync, mkdirSync, readdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { categories, withChangelog, type WikiArticle } from "../src/wiki/catalog.ts";
import { renderMarkdown } from "../src/wiki/markdown.ts";
import { loadArticles, read, repo } from "./wikiFacts.ts";

const REPOSITORY = "https://github.com/traczpol-ai/huherko-fakesmtp";

/** GitHub shows the file name as the title of the page and replaces "-" with spaces. */
export function pageName(article: WikiArticle): string {
    return article.title.replace(/[\\/:*?"<>|#%,[\]]/g, "").replace(/\s+/g, "-");
}

/** The id that GitHub gives a heading. */
export function githubAnchor(heading: string): string {
    return heading.toLowerCase().trim().replace(/[^\p{L}\p{N}\s_-]/gu, "").replace(/\s/g, "-");
}

function anchors(article: WikiArticle): Map<string, string> {
    const used = new Map<string, number>();
    return new Map(renderMarkdown(article.text).headings.map(h => {
        const base = githubAnchor(h.text);
        const n = used.get(base) ?? 0;
        used.set(base, n + 1);
        return [h.id, n ? `${base}-${n}` : base];
    }));
}

/** Applies the function to everything outside of code blocks and code spans. */
function outsideCode(text: string, change: (prose: string) => string): string {
    return text.split(/(^```[\s\S]*?^```[^\n]*$|`[^`\n]+`)/m).map((part, i) => i % 2 ? part : change(part)).join("");
}

/** Links may contain code in their label, so they are changed before the text is split at the code. */
function convertLinks(text: string, target: (url: string) => string | null): string {
    return text.split(/(^```[\s\S]*?^```[^\n]*$)/m).map((block, i) => i % 2 ? block
        : block.replace(/`[^`\n]+`(?!\]|[^[\n]*\]\()|(!?)\[((?:`[^`\n]*`|[^\]`\n])*)\]\(([^)\s]+)\)/g, (all, image, label, url) => {
            if (url === undefined) { return all; }
            const to = target(url);
            return to === null ? label : `${image}[${label}](${to})`;
        })).join("");
}

export function exportWiki(source: WikiArticle[], changelog: string): Map<string, string> {
    const articles = source.map(a => a.slug === "changelog" ? withChangelog(a, changelog) : a);
    const bySlug = new Map(articles.map(a => [a.slug, a]));
    const names = new Map(articles.map(a => [a.slug, pageName(a)]));
    const ids = new Map(articles.map(a => [a.slug, anchors(a)]));
    if (new Set([...names.values()].map(n => n.toLowerCase())).size !== names.size || [...names.values()].includes("Home")) { throw new Error("two articles with the same title"); }
    const pages = new Map<string, string>();

    const target = (from: WikiArticle) => (url: string): string | null => {
        const wiki = /^wiki:([\w-]*)(?:#([\w-]+))?$/.exec(url);
        if (wiki) {
            const slug = wiki[1] || from.slug;
            const page = names.get(slug);
            if (!page) { throw new Error(`${from.slug}: ${url}`); }
            const anchor = wiki[2] ? ids.get(slug)!.get(wiki[2]) : "";
            if (anchor === undefined) { throw new Error(`${from.slug}: ${url}`); }
            return page + (anchor ? "#" + anchor : "");
        }
        if (/^wiki\/[\w-]+\.png$/.test(url)) { return "images/" + url.slice(5); }
        if (url.startsWith("https://")) { return url; }
        // Files of the repository, used in the change log.
        if (/^[\w][\w./-]*$/.test(url) && !url.startsWith("api")) { return `${REPOSITORY}/blob/master/${url}`; }
        // Screens and addresses of a running server mean nothing on GitHub: only the text stays.
        return null;
    };

    const link = (a: WikiArticle) => `[${a.title}](${names.get(a.slug)})`;
    articles.forEach(a => {
        // GitHub would take "<name>" for HTML and hide it.
        const body = outsideCode(convertLinks(a.text, target(a)), prose => prose.replace(/<(?=[\w/!])/g, "&lt;"))
            // GitHub ends a table cell at a "|" even inside of a code span.
            .replace(/^\|.*\|$/gm, row => row.replace(/`[^`]+`/g, code => code.replace(/(?<!\\)\|/g, "\\|")));
        const facts = [["Where", a.where], ["Who can use it", a.access], ["Depends on", a.requires], ["Not verified", a.statusNote]].filter(([, v]) => v);
        const related = a.related.map(s => bySlug.get(s)!).filter(Boolean);
        pages.set(names.get(a.slug)! + ".md", [
            `*${a.summary}*`,
            facts.length ? "| | |\n| --- | --- |\n" + facts.map(([k, v]) => `| **${k}** | ${v} |`).join("\n") : "",
            body,
            related.length ? "## Related articles\n\n" + related.map(r => `- ${link(r)}: ${r.summary}`).join("\n") : "",
        ].filter(Boolean).join("\n\n") + "\n");
    });

    const groups = categories.map(c => ({ ...c, articles: articles.filter(a => a.category === c.id) })).filter(c => c.articles.length);
    pages.set("Home.md", [
        "Documentation of Huherko FakeSMTP, a mail server for tests. The same articles are in the program, in the tab **Wiki**; there they always describe the installed version, with search and without internet access.",
        `This Wiki describes the current state of the branch \`master\`. Downloads are on the page [Releases](${REPOSITORY}/releases).`,
        ...groups.map(c => `## ${c.title}\n\n${c.summary}\n\n${c.articles.map(a => `- ${link(a)}: ${a.summary}`).join("\n")}`),
    ].join("\n\n") + "\n");
    pages.set("_Sidebar.md", "**[Home](Home)**\n\n" + groups.map(c => `<details><summary><b>${c.title}</b></summary>\n\n${c.articles.map(a => `- ${link(a)}`).join("\n")}\n\n</details>`).join("\n\n") + "\n");
    pages.set("_Footer.md", `Published automatically from [the articles in the repository](${REPOSITORY}/tree/master/Huherko.FakeSmtp/ClientApp/src/wiki/articles). Changes made here are overwritten.\n`);
    return pages;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    const out = process.argv[2];
    if (!out) { console.error("Usage: node scripts/wiki-export.ts <folder>"); process.exit(64); }
    const pages = exportWiki(loadArticles(), read("CHANGELOG.md"));
    mkdirSync(join(out, "images"), { recursive: true });
    for (const [name, text] of pages) { writeFileSync(join(out, name), text); }
    const pictures = fileURLToPath(new URL("Huherko.FakeSmtp/ClientApp/public/wiki/", repo));
    const files = readdirSync(pictures).filter(f => f.endsWith(".png"));
    for (const f of files) { copyFileSync(join(pictures, f), join(out, "images", f)); }
    console.log(`${pages.size} pages and ${files.length} pictures written to ${out}`);
}
