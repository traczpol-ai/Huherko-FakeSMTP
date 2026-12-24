import { pinColorSchemeQueries } from "./previewColorScheme.ts";

// The document of the preview frame is made from the text of the message, without DOMParser: Safari applies the policy of the panel
// to a parsed document as well and reports every style attribute of the message as a violation.

export interface MessageDocumentOptions {
    /** Content-Security-Policy of the message document. */
    policy: string;
    /** The scheme that the preview shows now. */
    dark: boolean;
    /** Value of `color-scheme` for a message with dark styles of its own; null leaves the message as it is. */
    colorScheme: string | null;
}

/**
 * Puts the policy and the other settings in front of the message. They are the first thing in the document, so nothing in the
 * message comes before the policy; the parser puts them into <head>, also when the message has <html> and <head> tags of its own.
 */
export function messageDocument(html: string, options: MessageDocumentOptions): string {
    const scheme = options.colorScheme === null ? "" :
        `<meta name="color-scheme" content="${options.colorScheme}"><style>:root { color-scheme: ${options.colorScheme} !important; }</style>`;
    const message = html
        .replace(/<base\b[^>]*>/gi, "") // links open in a new tab, relative to nothing
        // prefers-color-scheme inside the frame follows the operating system, not the chosen scheme
        .replace(/(<style\b[^>]*>)([\s\S]*?)(<\/style|$)/gi, (_all, open: string, css: string, close: string) => open + pinColorSchemeQueries(css, options.dark) + close);
    return `<!DOCTYPE html><meta http-equiv="Content-Security-Policy" content="${options.policy}">` +
        `<meta name="referrer" content="no-referrer"><base target="_blank">${scheme}${message}`;
}

function attribute(tag: string, name: string): string | null {
    const found = new RegExp(`\\s${name}\\s*=\\s*(?:"([^"]*)"|'([^']*)'|([^\\s"'>]+))`, "i").exec(tag);
    return found ? found[1] ?? found[2] ?? found[3] ?? "" : null;
}

/** Contents of the <meta> tags with this name, in order. */
export function metaContents(html: string, name: string): string[] {
    return [...html.matchAll(/<meta\b(?:"[^"]*"|'[^']*'|[^"'>])*>/gi)]
        .filter(([tag]) => attribute(tag, "name")?.trim().toLowerCase() === name)
        .map(([tag]) => attribute(tag, "content") ?? "");
}

/** Contents of the <style> elements. */
export function styleSheets(html: string): string[] {
    return [...html.matchAll(/<style\b[^>]*>([\s\S]*?)(?:<\/style|$)/gi)].map(m => m[1]);
}
