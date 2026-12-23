/**
 * A small, safe Markdown renderer for the built-in wiki. Everything that is not markup is HTML-escaped, raw HTML is never
 * passed through, links and images are restricted to an allow-list. Supported: headings 1-4, paragraphs, nested lists,
 * tables, fenced code, callouts (> [!NOTE], [!TIP], [!WARNING]), bold, inline code, links and images.
 */
import { createIdAllocator, escapeHtml, plainText, slug } from "./text.ts";

export { escapeHtml, slug };

export interface WikiHeading { id: string; text: string; level: number; }
export interface RenderOptions {
    /** Slug of the article: headings then get a link to themselves. */
    article?: string;
}

/** wiki:article#section -> #/wiki/article?section=section */
export function wikiHref(url: string): string | null {
    const m = /^wiki:([a-z0-9-]*)(?:#([a-z0-9-]+))?$/.exec(url);
    if (!m) { return null; }
    return "#/wiki" + (m[1] ? "/" + m[1] : "") + (m[2] ? "?section=" + m[2] : "");
}

function safeLink(url: string): string | null {
    if (url.startsWith("wiki:")) { return wikiHref(url); }
    if (/^#\/[\w\-/]*(\?[\w=&-]*)?$/.test(url)) { return url; }
    if (/^\/api(\/[\w\-./{}]*)?$/.test(url) && !url.includes("..")) { return url; }
    if (/^https:\/\/[\w.-]+(\/[\w\-./?=&#%]*)?$/.test(url)) { return url; }
    return null;
}

function safeImage(url: string): string | null {
    return /^wiki\/[\w-]+\.png$/.test(url) ? url : null;
}

function inline(raw: string): string {
    let out = "";
    let rest = raw;
    // One token at a time, so that nothing inside a code span or an attribute is interpreted again.
    const token = /`([^`]+)`|!\[([^\]]*)\]\(([^)\s]+)\)|\[((?:`[^`]*`|[^\]`])+)\]\(([^)\s]+)\)|\*\*([^*]+(?:\*(?!\*)[^*]+)*)\*\*/;
    while (rest) {
        const m = token.exec(rest);
        if (!m) { break; }
        out += escapeHtml(rest.slice(0, m.index));
        rest = rest.slice(m.index + m[0].length);
        if (m[1] !== undefined) {
            out += "<code>" + escapeHtml(m[1]) + "</code>";
        } else if (m[3] !== undefined) {
            const src = safeImage(m[3]);
            // All screenshots are 1920x1080: the fixed size keeps the page from jumping while they load.
            out += src ? `<img src="${src}" alt="${escapeHtml(plainText(m[2]))}" class="wiki-img" width="1920" height="1080" />` : escapeHtml(m[0]);
        } else if (m[5] !== undefined) {
            const href = safeLink(m[5]);
            const label = inline(m[4]);
            const external = href?.startsWith("https://");
            out += href ? `<a href="${escapeHtml(href)}"${external ? ' target="_blank" rel="noopener noreferrer"' : ""}>${label}</a>` : label;
        } else {
            out += "<strong>" + inline(m[6]) + "</strong>";
        }
    }
    return out + escapeHtml(rest);
}

const FENCE = /^```([\w-]*)\s*$/;
const HEADING = /^(#{1,4})\s+(.*)$/;
const ITEM = /^(\s*)([-*]|\d+\.)\s+(.*)$/;
const TABLE_RULE = /^\|[\s:|-]+\|$/;
const CALLOUTS: Record<string, string> = { NOTE: "Note", TIP: "Tip", WARNING: "Warning" };

/** Splits a table row at "|"; "\|" and a "|" inside a code span belong to the cell. */
function cells(row: string): string[] {
    const out: string[] = [];
    let cell = "";
    let code = false;
    for (let i = 1; i < row.length; i++) {
        if (row[i] === "\\" && row[i + 1] === "|") { cell += "|"; i++; continue; }
        if (row[i] === "`") { code = !code; }
        if (row[i] === "|" && !code) { out.push(cell.trim()); cell = ""; } else { cell += row[i]; }
    }
    if (cell.trim()) { out.push(cell.trim()); }
    return out;
}

export function renderMarkdown(markdown: string, options: RenderOptions = {}): { html: string; headings: WikiHeading[] } {
    const headings: WikiHeading[] = [];
    const allocateId = createIdAllocator();

    function list(lines: string[]): string {
        const first = ITEM.exec(lines[0])!;
        const indent = first[1].length;
        const ordered = /\d/.test(first[2]);
        const items: string[][] = [];
        for (const line of lines) {
            const m = ITEM.exec(line);
            if (m && m[1].length <= indent) { items.push([m[3]]); } else { items[items.length - 1].push(line); }
        }
        const start = ordered ? parseInt(first[2], 10) : 1;
        const open = ordered ? (start !== 1 ? `<ol start="${start}">` : "<ol>") : "<ul>";
        return open + items.map(([text, ...children]) => {
            // The text of an item may continue on indented lines; the rest (nested list, image, code) is rendered as blocks.
            while (children.length && children[0].trim() && !ITEM.test(children[0]) && !/^\s*(```|!\[|>|\|)/.test(children[0])) {
                text += " " + children.shift()!.trim();
            }
            const pad = Math.min(...children.filter(c => c.trim()).map(c => c.length - c.trimStart().length));
            return "<li>" + inline(text) + (children.some(c => c.trim()) ? blocks(children.map(c => c.slice(pad))) : "") + "</li>";
        }).join("") + (ordered ? "</ol>" : "</ul>");
    }

    function blocks(lines: string[]): string {
        const out: string[] = [];
        let paragraph: string[] = [];
        const flush = () => {
            if (paragraph.length) { out.push("<p>" + inline(paragraph.join(" ")) + "</p>"); paragraph = []; }
        };
        let i = 0;
        while (i < lines.length) {
            const line = lines[i];
            const fence = FENCE.exec(line);
            if (fence) {
                flush();
                const code: string[] = [];
                for (i++; i < lines.length && !lines[i].startsWith("```"); i++) { code.push(lines[i]); }
                i++;
                out.push(`<div class="wiki-code"><button type="button" class="wiki-copy" title="Copy to the clipboard">Copy</button><pre tabindex="0"><code${fence[1] ? ` class="language-${fence[1]}"` : ""}>`
                    + escapeHtml(code.join("\n")) + "</code></pre></div>");
                continue;
            }
            const heading = HEADING.exec(line);
            if (heading) {
                flush();
                const level = heading[1].length;
                const text = plainText(heading[2]);
                const id = allocateId(text);
                headings.push({ id, text, level });
                const anchor = options.article && level > 1
                    ? ` <a class="wiki-anchor" href="${wikiHref(`wiki:${slug(options.article)}#${id}`)}" aria-label="Link to this section">#</a>` : "";
                out.push(`<h${level} id="${id}">${inline(heading[2])}${anchor}</h${level}>`);
                i++;
                continue;
            }
            if (ITEM.test(line)) {
                flush();
                const indent = ITEM.exec(line)![1].length;
                const ordered = /^\s*\d/.test(line);
                const body = [line];
                for (i++; i < lines.length; i++) {
                    const item = ITEM.exec(lines[i]);
                    if (item && item[1].length <= indent && /\d/.test(item[2]) !== ordered) { break; }
                    if (item || /^\s+\S/.test(lines[i])) { body.push(lines[i]); continue; }
                    // A blank line keeps the list open only when the list goes on after it.
                    if (!lines[i].trim() && i + 1 < lines.length && (/^\s+\S/.test(lines[i + 1]) || (ITEM.test(lines[i + 1]) && /^\s*\d/.test(lines[i + 1]) === ordered))) { body.push(""); continue; }
                    break;
                }
                out.push(list(body));
                continue;
            }
            if (line.startsWith(">")) {
                flush();
                const quote: string[] = [];
                for (; i < lines.length && lines[i].startsWith(">"); i++) { quote.push(lines[i].replace(/^>\s?/, "")); }
                const kind = /^\[!(NOTE|TIP|WARNING)\]\s*$/.exec(quote[0])?.[1];
                out.push(kind
                    ? `<div class="wiki-callout wiki-callout-${kind.toLowerCase()}" role="note"><p class="wiki-callout-title">${CALLOUTS[kind]}</p>${blocks(quote.slice(1))}</div>`
                    : "<blockquote>" + blocks(quote) + "</blockquote>");
                continue;
            }
            if (line.startsWith("|") && i + 1 < lines.length && TABLE_RULE.test(lines[i + 1])) {
                flush();
                const head = cells(line);
                const rows: string[][] = [];
                for (i += 2; i < lines.length && lines[i].startsWith("|"); i++) { rows.push(cells(lines[i])); }
                out.push('<div class="wiki-table" tabindex="0"><table><thead><tr>' + head.map(h => "<th>" + inline(h) + "</th>").join("") + "</tr></thead><tbody>"
                    + rows.map(r => "<tr>" + r.map(c => "<td>" + inline(c) + "</td>").join("") + "</tr>").join("") + "</tbody></table></div>");
                continue;
            }
            if (!line.trim()) { flush(); } else { paragraph.push(line.trim()); }
            i++;
        }
        flush();
        return out.join("\n");
    }

    return { html: blocks(markdown.replace(/\r\n/g, "\n").split("\n")), headings };
}
