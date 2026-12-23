/**
 * The articles of the wiki: front matter parser, categories and navigation. Pure code without imports of the articles
 * themselves, so the same rules run in the browser, in the unit tests and in the completeness report (scripts/wiki-report.ts).
 */
export type WikiStatus = "verified" | "partly-verified" | "not-verified" | "deprecated";

export interface WikiArticle {
    slug: string;
    title: string;
    summary: string;
    category: string;
    order: number;
    /** Shown only to administrators in the menu and the search. The text itself is public documentation, not a secret. */
    admin: boolean;
    keywords: string[];
    related: string[];
    /** Ids of the feature inventory (tools/qa/features.py) that this article documents. */
    features: string[];
    /** "At a glance" facts shown above the text; empty for articles that do not describe one function. */
    where: string;
    access: string;
    requires: string;
    status: WikiStatus | "";
    statusNote: string;
    text: string;
}

export interface WikiCategory { id: string; title: string; summary: string; }

export const categories: WikiCategory[] = [
    { id: "introduction", title: "Introduction", summary: "What the program is, what it can do and what it needs." },
    { id: "installation", title: "Installation and startup", summary: "Install, first start, update and uninstall." },
    { id: "interface", title: "User interface", summary: "Screens, menus, buttons and the Settings dialog." },
    { id: "features", title: "Features", summary: "Signing in, API tokens, relay, branding and other functions, one article each." },
    { id: "smtp", title: "Mail servers", summary: "SMTP, IMAP and POP3: configuration, connections and message processing." },
    { id: "messages", title: "Message management", summary: "Read, search, sort, share, import, export and delete messages." },
    { id: "configuration", title: "Configuration", summary: "Every setting, its default and where to change it." },
    { id: "security", title: "Security", summary: "Accounts, permissions, access rules, certificates and limits." },
    { id: "diagnostics", title: "Diagnostics", summary: "Logs, error messages and troubleshooting." },
    { id: "api", title: "API and integrations", summary: "REST API: authentication, endpoints and examples." },
    { id: "developer", title: "Developer documentation", summary: "Code structure, building, extending and testing." },
    { id: "faq", title: "FAQ", summary: "Short answers to common questions." },
    { id: "changes", title: "Change history", summary: "Versions, new functions, fixes and changed settings." },
];

const STATUSES = ["verified", "partly-verified", "not-verified", "deprecated"];
const KEYS = ["title", "summary", "order", "admin", "keywords", "related", "features", "where", "access", "requires", "status", "statusNote"];

/** Reads "---\nkey: value\n---\ntext". Throws on anything unexpected: a broken article must fail the tests, not vanish. */
export function parseArticle(category: string, slug: string, source: string): WikiArticle {
    const m = /^---\n([\s\S]*?)\n---\n([\s\S]*)$/.exec(source.replace(/\r\n/g, "\n"));
    if (!m) { throw new Error(`${category}/${slug}: no front matter`); }
    const values: Record<string, string> = {};
    for (const line of m[1].split("\n")) {
        const at = line.indexOf(":");
        const key = line.slice(0, at).trim();
        if (at < 1 || !KEYS.includes(key)) { throw new Error(`${category}/${slug}: unknown front matter line "${line}"`); }
        values[key] = line.slice(at + 1).trim();
    }
    if (!values.title || !values.summary) { throw new Error(`${category}/${slug}: title and summary are required`); }
    if (values.status && !STATUSES.includes(values.status)) { throw new Error(`${category}/${slug}: unknown status "${values.status}"`); }
    const items = (key: string) => (values[key] ?? "").split(",").map(v => v.trim()).filter(Boolean);
    return {
        slug, category, title: values.title, summary: values.summary, order: Number(values.order ?? 100), admin: values.admin === "true",
        keywords: items("keywords"), related: items("related"), features: items("features"),
        where: values.where ?? "", access: values.access ?? "", requires: values.requires ?? "",
        status: (values.status ?? "") as WikiArticle["status"], statusNote: values.statusNote ?? "", text: m[2].trim(),
    };
}

/** Builds the sorted list of articles from { "./articles/<category>/<slug>.md": text }. */
export function buildCatalog(files: Record<string, string>): WikiArticle[] {
    const rank = new Map(categories.map((c, i) => [c.id, i]));
    const seen = new Set<string>();
    const articles = Object.entries(files).map(([path, source]) => {
        const m = /([a-z]+)\/([a-z0-9-]+)\.md$/.exec(path);
        if (!m || !rank.has(m[1])) { throw new Error(`${path}: not in a known category`); }
        if (seen.has(m[2])) { throw new Error(`${path}: duplicate article name`); }
        seen.add(m[2]);
        return parseArticle(m[1], m[2], source);
    });
    return articles.sort((a, b) => rank.get(a.category)! - rank.get(b.category)! || a.order - b.order || a.title.localeCompare(b.title));
}

/** The articles before and after the given one, in menu order. */
export function neighbours(articles: WikiArticle[], slug: string): { previous: WikiArticle | null; next: WikiArticle | null } {
    const at = articles.findIndex(a => a.slug === slug);
    return { previous: at > 0 ? articles[at - 1] : null, next: at >= 0 && at < articles.length - 1 ? articles[at + 1] : null };
}

/** The text of the change history: CHANGELOG.md of the repository without its first heading. */
export function withChangelog(article: WikiArticle, changelog: string): WikiArticle {
    return { ...article, text: article.text + "\n\n" + changelog.replace(/\r\n/g, "\n").replace(/^# .*\n/, "").trim() };
}
