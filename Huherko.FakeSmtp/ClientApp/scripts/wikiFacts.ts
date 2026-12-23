/**
 * Reads the facts that the wiki has to describe from the source code of the server and of the panel: settings with their
 * defaults, command-line arguments, endpoints, audit events, screens, MSI properties. The tests compare them with the
 * articles and scripts/wiki-report.ts counts them. No packages, so it runs in the CI job without npm ci.
 */
import { existsSync, readdirSync, readFileSync } from "node:fs";
import { buildCatalog, type WikiArticle } from "../src/wiki/catalog.ts";

export const repo = new URL("../../../", import.meta.url);
export const read = (path: string) => readFileSync(new URL(path, repo), "utf8").replace(/^\uFEFF/, "").replace(/\r\n/g, "\n");
export const exists = (path: string) => existsSync(new URL(path, repo));

const client = "Huherko.FakeSmtp/ClientApp/";

export function loadArticles(): WikiArticle[] {
    const root = client + "src/wiki/articles/";
    const files: Record<string, string> = {};
    for (const category of readdirSync(new URL(root, repo))) {
        for (const file of readdirSync(new URL(root + category, repo))) { files[`${category}/${file}`] = read(`${root}${category}/${file}`); }
    }
    return buildCatalog(files);
}

/** Text without comments, so that JSON.parse can read appsettings.json. Strings may contain "//". */
export function parseJsonWithComments(text: string): any {
    const plain = text.replace(/"(?:[^"\\]|\\.)*"|\/\/[^\n]*|\/\*[\s\S]*?\*\//g, m => m.startsWith("\"") ? m : "").replace(/,(\s*[}\]])/g, "$1");
    return JSON.parse(plain);
}

export interface Setting { section: string; name: string; type: string; /** Effective default as text; null when the code computes it. */ fallback: string | null; }

/** Read-only and computed properties are no settings. */
/** Settings whose default is too long for a table. */
const LONG = ["ServerOptions:HtmlValidateConfig"];
const NOT_SETTINGS = ["RelayOptions:IsEnabled", "RelayOptions:IsExternalDeliveryAllowed"];

export function settings(): Setting[] {
    const file = parseJsonWithComments(read("Huherko.FakeSmtp/appsettings.json"));
    const out: Setting[] = [];
    for (const section of ["ServerOptions", "RelayOptions", "ClientOptions", "DesktopOptions"]) {
        const source = read(`Huherko.FakeSmtp/Server/Settings/${section}.cs`);
        const body = source.slice(source.indexOf(`record ${section}`)).split(/\n {4}\}/)[0];
        for (const m of body.matchAll(/^ {8}public ([\w?[\]]+) (\w+)\s*(?:\{[^\n]*\}|\n)?(?:\s*=\s*([^;\n]+);)?/gm)) {
            const [, type, name, initial] = m;
            if (NOT_SETTINGS.includes(`${section}:${name}`)) { continue; }
            const configured = file[section]?.[name];
            const text = configured !== undefined ? (configured === null ? "" : typeof configured === "object" && !Object.keys(configured).length ? "" : typeof configured === "object" ? JSON.stringify(configured) : String(configured))
                : initial === undefined ? (type === "bool" ? "false" : "")
                    : /^("")|null|\[\]|string\.Empty|System\.Array/.test(initial) ? "" : /^"|^[\d-]|^true|^false/.test(initial) ? initial.replace(/^"|"$/g, "")
                        : /^\w+\.\w+$/.test(initial) ? initial.split(".")[1] : null;
            out.push({ section, name, type, fallback: LONG.includes(`${section}:${name}`) ? null : text });
        }
    }
    return out;
}

/** Arguments of the program: name and whether a value follows. */
export function commandLine(): { name: string; value: boolean }[] {
    const source = read("Huherko.FakeSmtp/CommandLineParser.cs");
    const hidden = ["applicationName"];
    return [...source.matchAll(/(?:^\s*\{ |options\.Add\(\s*)"([\w|?-]+)(=?)"/gm)]
        .map(m => ({ name: m[1].split("|").find(n => n.length > 1)!, value: m[2] === "=" }))
        .filter(a => !hidden.includes(a.name));
}

export interface Endpoint { method: string; path: string; }
export const normalPath = (path: string) => path.split("?")[0].toLowerCase().replace(/\{[^}]*\}/g, "{}").replace(/\/$/, "");

export function endpoints(): Endpoint[] {
    const doc = JSON.parse(read("tools/qa/inventory/openapi.json"));
    return Object.entries<any>(doc.paths).flatMap(([path, item]) => Object.keys(item)
        .filter(m => ["get", "post", "put", "delete", "patch"].includes(m)).map(m => ({ method: m.toUpperCase(), path })));
}

/** Endpoints of the panel that are not part of the OpenAPI document. */
export const pages: Endpoint[] = [{ method: "GET", path: "/setup" }, { method: "POST", path: "/setup" }];

export function auditActions(): string[] {
    const source = read("Huherko.FakeSmtp/Server/Audit/AuditEntry.cs") + read("Huherko.FakeSmtp/Server/FileLog/FileLogService.cs");
    return [...new Set([...source.matchAll(/"((?:file_log|[a-z_]+)\.[a-z_]+(?:\.[a-z_]+)*)"/g)].map(m => m[1]))];
}

export function msiProperties(): string[] {
    // Built-in names of Windows Installer and values that only the wizard uses.
    const internal = /^(ARP|WIXUI_|FAKESMTP_|CREATE_ADMIN$|ADMIN_PASSWORD_CONFIRM$|.*_UI$)/;
    const source = read("deploy/windows/msi/Package.wxs") + read("deploy/windows/msi/Ui.wxs");
    return [...new Set([...source.matchAll(/<Property Id="([A-Z][A-Z0-9_]*)"([^>]*)/g)].filter(m => /Secure="yes"/.test(m[2])).map(m => m[1]))].filter(p => !internal.test(p));
}

/** Functions that validation expressions can call. */
export function scriptFunctions(): string[] {
    return [...new Set([...read("Huherko.FakeSmtp/Server/ScriptingHost.cs").matchAll(/SetValue\("(\w+)", \((?:Func|Action)/g)].map(m => m[1]))];
}

export interface Feature { id: string; area: string; name: string; }

/** The feature inventory of the QA suite (tools/qa/features.py), read as text: tuples of (id, area, name, ...). */
export function features(): Feature[] {
    const source = read("tools/qa/features.py");
    const text = /"((?:[^"\\]|\\.)*)"/.source;
    return [...source.matchAll(new RegExp(`^\\s*\\(${text},\\s*${text},\\s*${text}`, "gm"))].map(m => ({ id: m[1], area: m[2], name: m[3] }));
}

/** Every "?" of the panel: file, article and section. */
export function helpLinks(): { file: string; article: string; section: string }[] {
    const out: { file: string; article: string; section: string }[] = [];
    const root = client + "src/components/";
    for (const file of readdirSync(new URL(root, repo)).filter(f => f.endsWith(".vue"))) {
        for (const m of read(root + file).matchAll(/<helplink article="([\w-]+)"(?: section="([\w-]+)")?/g)) { out.push({ file, article: m[1], section: m[2] ?? "" }); }
    }
    return out;
}

/** The inline code spans of an article, outside of code blocks. */
export function codeSpans(text: string): string[] {
    return [...text.replace(/^```[\s\S]*?^```/gm, "").matchAll(/`([^`\n]+)`/g)].map(m => m[1]);
}

export function codeBlocks(text: string): { language: string; code: string }[] {
    return [...text.matchAll(/^```(\w*)\n([\s\S]*?)^```/gm)].map(m => ({ language: m[1], code: m[2] }));
}

/** Rows of all tables: the cells without the outer bars. */
export function tableRows(text: string): string[][] {
    return text.split("\n").filter(l => /^\|/.test(l) && !/^\|[\s:|-]+\|$/.test(l)).map(l => l.slice(1, -1).split(/(?<!\\)\|/).map(c => c.trim()));
}

/** "`GET /api/x`" in the text or a table row with the method and the path in two cells. */
export function describedEndpoints(articles: WikiArticle[]): { slug: string; key: string }[] {
    const out: { slug: string; key: string }[] = [];
    for (const a of articles.filter(x => x.category === "api")) {
        for (const span of codeSpans(a.text)) {
            const m = /^(GET|POST|PUT|DELETE|PATCH) (\/?\S+)$/.exec(span);
            if (m) { out.push({ slug: a.slug, key: `${m[1]} ${normalPath(m[2].replace(/^\/?/, "/"))}` }); }
        }
        for (const cells of tableRows(a.text)) {
            const methods = (cells[0] ?? "").replace(/`/g, "").split(/,\s*/);
            const path = codeSpans(cells[1] ?? "")[0];
            if (methods.every(m => /^(GET|POST|PUT|DELETE|PATCH)$/.test(m)) && path) { methods.forEach(m => out.push({ slug: a.slug, key: `${m} ${normalPath(path.replace(/^\/?/, "/"))}` })); }
        }
    }
    return out;
}
