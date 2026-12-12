/** A small, safe Markdown renderer for the built-in wiki: all text is HTML-escaped first, links and images are restricted to local targets. */
export interface WikiHeading { id: string; text: string; level: number; }

export function escapeHtml(text: string): string {
    return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&#39;");
}

export function slug(text: string): string {
    return text.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "");
}

function safeLink(url: string): string | null {
    if (/^#\/[\w\-/]*(\?[\w=&\-]*)?$/.test(url)) { return url; }
    if (/^\/api(\/[\w\-./{}]*)?$/.test(url)) { return url; }
    if (/^https:\/\/[\w.\-]+(\/[\w\-./?=&#%]*)?$/.test(url)) { return url; }
    return null;
}

function safeImage(url: string): string | null {
    return /^wiki\/[\w\-]+\.png$/.test(url) ? url : null;
}

function inline(raw: string): string {
    let text = escapeHtml(raw);
    text = text.replace(/`([^`]+)`/g, (_m, c) => "<code>" + c + "</code>");
    text = text.replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>");
    text = text.replace(/!\[([^\]]*)\]\(([^)\s]+)\)/g, (m, alt, url) => {
        const ok = safeImage(url);
        return ok ? `<img src="${ok}" alt="${alt}" class="wiki-img" />` : m;
    });
    text = text.replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, (m, label, url) => {
        const ok = safeLink(url.replace(/&amp;/g, "&"));
        if (!ok) { return label; }
        const external = ok.startsWith("https://");
        return `<a href="${escapeHtml(ok)}"${external ? ' target="_blank" rel="noopener noreferrer"' : ""}>${label}</a>`;
    });
    return text;
}

export function renderMarkdown(markdown: string): { html: string; headings: WikiHeading[] } {
    const lines = markdown.replace(/\r\n/g, "\n").split("\n");
    const out: string[] = [];
    const headings: WikiHeading[] = [];
    let i = 0;
    let paragraph: string[] = [];
    const usedIds = new Map<string, number>();
    const flush = () => {
        if (paragraph.length) { out.push("<p>" + inline(paragraph.join(" ")) + "</p>"); paragraph = []; }
    };
    while (i < lines.length) {
        const line = lines[i];
        if (line.startsWith("```")) {
            flush();
            const code: string[] = [];
            i++;
            while (i < lines.length && !lines[i].startsWith("```")) { code.push(lines[i]); i++; }
            i++;
            out.push("<pre><code>" + escapeHtml(code.join("\n")) + "</code></pre>");
            continue;
        }
        const heading = /^(#{1,3})\s+(.*)$/.exec(line);
        if (heading) {
            flush();
            const level = heading[1].length;
            const baseId = slug(heading[2]) || "section";
            const seen = usedIds.get(baseId) ?? 0;
            usedIds.set(baseId, seen + 1);
            const id = seen === 0 ? baseId : `${baseId}-${seen + 1}`;
            headings.push({ id, text: heading[2], level });
            out.push(`<h${level} id="${id}">${inline(heading[2])}</h${level}>`);
            i++;
            continue;
        }
        if (/^\s*[-*]\s+/.test(line) || /^\s*\d+\.\s+/.test(line)) {
            flush();
            const ordered = /^\s*\d+\./.test(line);
            const items: string[] = [];
            while (i < lines.length && (/^\s*[-*]\s+/.test(lines[i]) || /^\s*\d+\.\s+/.test(lines[i]))) {
                items.push("<li>" + inline(lines[i].replace(/^\s*([-*]|\d+\.)\s+/, "")) + "</li>");
                i++;
            }
            out.push((ordered ? "<ol>" : "<ul>") + items.join("") + (ordered ? "</ol>" : "</ul>"));
            continue;
        }
        if (line.startsWith("|") && i + 1 < lines.length && /^\|[\s:|-]+\|$/.test(lines[i + 1])) {
            flush();
            const cells = (row: string) => row.replace(/^\||\|$/g, "").split("|").map(c => c.trim());
            const head = cells(line);
            i += 2;
            const rows: string[][] = [];
            while (i < lines.length && lines[i].startsWith("|")) { rows.push(cells(lines[i])); i++; }
            out.push("<table><thead><tr>" + head.map(h => "<th>" + inline(h) + "</th>").join("") + "</tr></thead><tbody>"
                + rows.map(r => "<tr>" + r.map(c => "<td>" + inline(c) + "</td>").join("") + "</tr>").join("") + "</tbody></table>");
            continue;
        }
        if (line.trim() === "") { flush(); i++; continue; }
        paragraph.push(line.trim());
        i++;
    }
    flush();
    return { html: out.join("\n"), headings };
}
