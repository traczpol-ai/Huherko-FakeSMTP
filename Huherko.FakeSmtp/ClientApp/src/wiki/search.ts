/**
 * Full-text search over the wiki, in the browser only (no request leaves the page). Articles are split into sections by
 * heading; case and diacritics do not matter. Every word must match; when nothing does, words with one typo are tried.
 */
import type { WikiArticle } from "./catalog.ts";
import { createIdAllocator, fold, plainText } from "./text.ts";

export interface WikiSearchResult { article: string; title: string; category: string; id: string; heading: string; snippet: string; score: number; }

interface Section { id: string; heading: string; body: string; foldedHeading: string; foldedBody: string; }
interface Entry { article: WikiArticle; title: string; keywords: string[]; sections: Section[]; }

export type SearchIndex = Entry[];

const STOP_WORDS = new Set(["a", "an", "the", "how", "to", "do", "is", "of", "in", "on", "for", "and", "or", "can", "what"]);

/** Body text for matching and snippets: no table rules, no image or link targets. */
function clean(lines: string[]): string {
    return lines
        .filter(l => !/^\|[\s:|-]+\|$/.test(l) && !/^```/.test(l) && !/^>\s*\[!/.test(l))
        .map(l => plainText(l).replace(/^\s*(>|[-*]|\d+\.)\s+/, "").replace(/\s*\|\s*/g, " · ").replace(/^ · | · $/g, ""))
        .join(" ").replace(/\s+/g, " ").trim();
}

export function sectionsOf(article: Pick<WikiArticle, "title" | "text">): Section[] {
    const allocateId = createIdAllocator();
    const sections: { id: string; heading: string; lines: string[] }[] = [{ id: "", heading: article.title, lines: [] }];
    let inCode = false;
    for (const line of article.text.replace(/\r\n/g, "\n").split("\n")) {
        if (/^\s*```/.test(line)) { inCode = !inCode; }
        const m = inCode ? null : /^(#{1,4})\s+(.*)$/.exec(line);
        if (m) {
            const heading = plainText(m[2]);
            sections.push({ id: allocateId(heading), heading, lines: [] });
        } else {
            sections[sections.length - 1].lines.push(line);
        }
    }
    return sections.map(s => {
        const body = clean(s.lines);
        return { id: s.id, heading: s.heading, body, foldedHeading: fold(s.heading), foldedBody: fold(body) };
    });
}

export function buildIndex(articles: WikiArticle[]): SearchIndex {
    return articles.map(article => {
        const sections = sectionsOf(article);
        const lead = [article.summary, article.where, article.requires].filter(Boolean).join(" ");
        sections[0].body = (lead + " " + sections[0].body).trim();
        sections[0].foldedBody = fold(sections[0].body);
        return { article, title: fold(article.title), keywords: article.keywords.map(fold), sections };
    });
}

export function queryWords(query: string): string[] {
    const words = fold(query).split(/[\s"„”()]+/).map(w => w.replace(/^[.,;:!?]+|[.,;:!?]+$/g, "")).filter(w => w.length >= 2);
    const meaningful = words.filter(w => !STOP_WORDS.has(w));
    return [...new Set(meaningful.length ? meaningful : words)].slice(0, 8);
}

function startsWord(text: string, word: string): boolean {
    for (let at = text.indexOf(word); at >= 0; at = text.indexOf(word, at + 1)) {
        if (at === 0 || !/[a-z0-9]/.test(text[at - 1])) { return true; }
    }
    return false;
}

function scoreSection(entry: Entry, section: Section, words: string[]): number {
    const lead = section.id === "";
    let score = 0;
    for (const w of words) {
        const inTitle = entry.title.includes(w);
        const inKeywords = entry.keywords.some(k => k.includes(w));
        const inHeading = !lead && section.foldedHeading.includes(w);
        const inBody = section.foldedBody.includes(w);
        // Title and keywords describe the whole article: they let any section match, but only its beginning profits fully.
        if (!inTitle && !inKeywords && !inHeading && !inBody) { return 0; }
        if (inTitle) { score += lead ? (startsWord(entry.title, w) ? 40 : 25) : 3; }
        if (inKeywords) { score += lead ? (entry.keywords.includes(w) ? 30 : 15) : 1; }
        if (inHeading) { score += startsWord(section.foldedHeading, w) ? 22 : 14; }
        if (inBody) { score += (startsWord(section.foldedBody, w) ? 4 : 1) + Math.min(3, section.foldedBody.split(w).length - 2); }
        if (!inBody && !inHeading && !lead) { score -= 3; }
    }
    if (words.length > 1) {
        const phrase = words.join(" ");
        if (section.foldedHeading.includes(phrase)) { score += 20; }
        if (section.foldedBody.includes(phrase)) { score += 8; }
    }
    return Math.max(score, 0);
}

function snippetOf(section: Section, words: string[]): string {
    const hits = words.map(w => section.foldedBody.indexOf(w)).filter(i => i >= 0);
    // fold() may change the length of a text (ß), so the position is only approximate; it is good enough for a snippet.
    let start = Math.max(0, (hits.length ? Math.min(...hits) : 0) - 50);
    if (start > 0) { start = section.body.indexOf(" ", start) + 1; }
    const text = section.body.slice(start, start + 170);
    return (start > 0 ? "…" : "") + text + (start + 170 < section.body.length ? "…" : "");
}

/** Reference texts for few readers: they mention everything, so the articles about the functions go first. */
const SPECIAL = new Set(["api", "developer", "changes"]);

function run(index: SearchIndex, words: string[]): WikiSearchResult[] {
    const out: WikiSearchResult[] = [];
    for (const entry of index) {
        for (const section of entry.sections) {
            const score = scoreSection(entry, section, words) * (SPECIAL.has(entry.article.category) ? 0.6 : 1);
            if (score > 0) {
                out.push({
                    article: entry.article.slug, title: entry.article.title, category: entry.article.category,
                    id: section.id, heading: section.id ? section.heading : "", snippet: snippetOf(section, words), score,
                });
            }
        }
    }
    return out.sort((a, b) => b.score - a.score);
}

/** True when the words differ by at most one inserted, missing, replaced or swapped letter. */
export function nearlyEqual(a: string, b: string): boolean {
    if (Math.abs(a.length - b.length) > 1) { return false; }
    let i = 0;
    while (i < a.length && a[i] === b[i]) { i++; }
    let j = 0;
    while (j < a.length - i && j < b.length - i && a[a.length - 1 - j] === b[b.length - 1 - j]) { j++; }
    const restA = a.length - i - j;
    const restB = b.length - i - j;
    return (restA <= 1 && restB <= 1) || (restA === 2 && restB === 2 && a[i] === b[i + 1] && a[i + 1] === b[i]);
}

function correct(index: SearchIndex, word: string): string | null {
    const known = (text: string) => text.includes(word);
    if (word.length < 4 || index.some(e => known(e.title) || e.keywords.some(known) || e.sections.some(s => known(s.foldedHeading) || known(s.foldedBody)))) { return word; }
    const counts = new Map<string, number>();
    for (const e of index) {
        for (const text of [e.title, ...e.keywords, ...e.sections.flatMap(s => [s.foldedHeading, s.foldedBody])]) {
            for (const w of text.match(/[a-z0-9]{3,}/g) ?? []) {
                if (nearlyEqual(w, word)) { counts.set(w, (counts.get(w) ?? 0) + 1); }
            }
        }
    }
    return [...counts].sort((a, b) => b[1] - a[1])[0]?.[0] ?? null;
}

/** At most `perArticle` hits of one article, so that one long article cannot fill the list. */
export function searchWiki(index: SearchIndex, query: string, limit = 30, perArticle = 4): { results: WikiSearchResult[]; corrected: string } {
    const words = queryWords(query);
    if (words.length === 0) { return { results: [], corrected: "" }; }
    let results = run(index, words);
    let corrected = "";
    if (results.length === 0) {
        const fixed = words.map(w => correct(index, w));
        if (fixed.every(w => w !== null) && fixed.some((w, i) => w !== words[i])) {
            results = run(index, fixed as string[]);
            corrected = results.length ? fixed.join(" ") : "";
        }
    }
    const count = new Map<string, number>();
    results = results.filter(r => {
        const n = (count.get(r.article) ?? 0) + 1;
        count.set(r.article, n);
        return n <= perArticle;
    });
    return { results: results.slice(0, limit), corrected };
}
