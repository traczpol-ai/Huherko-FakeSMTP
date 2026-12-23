/** Text helpers shared by the wiki renderer and the wiki search. No imports, so node:test can load them without packages. */

// Letters that Unicode does not take apart: l with stroke, d with stroke, o with stroke, sharp s, ae, oe, dotless i.
const LETTERS: Record<string, string> = { "\u0142": "l", "\u0111": "d", "\u00f8": "o", "\u00df": "ss", "\u00e6": "ae", "\u0153": "oe", "\u0131": "i" };

/** Lower case without diacritics: "Załączniki" and "zalaczniki" become the same text. */
export function fold(text: string): string {
    return text.toLowerCase().normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/[\u0142\u0111\u00f8\u00df\u00e6\u0153\u0131]/g, c => LETTERS[c]);
}

export function escapeHtml(text: string): string {
    return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&#39;");
}

export function slug(text: string): string {
    return fold(text).replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "");
}

/** Gives every heading of one article a unique id; the renderer and the search must number duplicates in the same way. */
export function createIdAllocator(): (heading: string) => string {
    const used = new Map<string, number>();
    return heading => {
        const base = slug(heading) || "section";
        const seen = used.get(base) ?? 0;
        used.set(base, seen + 1);
        return seen === 0 ? base : `${base}-${seen + 1}`;
    };
}

/** The visible text of a line of Markdown. */
export function plainText(markdown: string): string {
    return markdown
        .replace(/!\[([^\]]*)\]\([^)]*\)/g, "$1")
        .replace(/\[([^\]]+)\]\([^)]*\)/g, "$1")
        .replace(/\*\*|`/g, "");
}
