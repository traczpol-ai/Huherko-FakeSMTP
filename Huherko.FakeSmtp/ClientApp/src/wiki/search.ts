/** Whole-wiki search: splits every page into sections (by heading) and ranks sections by how well they match the query words. */
import { slug } from "./markdown.ts";

export interface WikiPageSource { key: string; title: string; text: string; adminOnly?: boolean; }
export interface WikiSearchResult { page: string; pageTitle: string; id: string; heading: string; snippet: string; score: number; }

interface Section { heading: string; id: string; body: string; }

const cache = new Map<string, Section[]>();

export function sectionsOf(page: WikiPageSource): Section[] {
    const cached = cache.get(page.key + ":" + page.text.length);
    if (cached) { return cached; }
    const sections: Section[] = [];
    const used = new Map<string, number>();
    let current: Section = { heading: page.title, id: "", body: "" };
    let inCode = false;
    for (const line of page.text.replace(/\r\n/g, "\n").split("\n")) {
        if (line.startsWith("```")) { inCode = !inCode; }
        const m = !inCode ? /^(#{1,3})\s+(.*)$/.exec(line) : null;
        if (m) {
            sections.push(current);
            const base = slug(m[2]) || "section";
            const seen = used.get(base) ?? 0;
            used.set(base, seen + 1);
            current = { heading: m[2], id: seen === 0 ? base : `${base}-${seen + 1}`, body: "" };
        } else {
            current.body += line + "\n";
        }
    }
    sections.push(current);
    cache.set(page.key + ":" + page.text.length, sections);
    return sections;
}

function plain(text: string): string {
    return text.replace(/[`*|#]/g, " ").replace(/\[([^\]]+)\]\([^)]*\)/g, "$1").replace(/\s+/g, " ").trim();
}

export function searchWiki(pages: WikiPageSource[], query: string, limit = 25): WikiSearchResult[] {
    const words = query.toLowerCase().split(/\s+/).filter(w => w.length >= 2);
    if (words.length === 0) { return []; }
    const out: WikiSearchResult[] = [];
    for (const page of pages) {
        for (const s of sectionsOf(page)) {
            const heading = s.heading.toLowerCase();
            const body = plain(s.body);
            const lower = body.toLowerCase();
            let score = 0;
            let all = true;
            for (const w of words) {
                const inHeading = heading.includes(w);
                const inBody = lower.includes(w);
                if (!inHeading && !inBody) { all = false; break; }
                score += (inHeading ? 10 : 0) + (inBody ? 1 : 0);
            }
            if (!all || !s.id && !body) { continue; }
            const at = Math.max(0, lower.indexOf(words.find(w => lower.includes(w)) ?? words[0]));
            const start = Math.max(0, at - 40);
            out.push({ page: page.key, pageTitle: page.title, id: s.id, heading: s.heading, snippet: (start > 0 ? "…" : "") + body.substring(start, start + 110), score });
        }
    }
    return out.sort((a, b) => b.score - a.score).slice(0, limit);
}
