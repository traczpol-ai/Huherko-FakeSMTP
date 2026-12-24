// The Content-Security-Policy of the panel ignores style attributes that are parsed from HTML, also in a document made with DOMParser.
// The editor reads the colours and sizes of quoted and pasted text from them, so they are parsed under another name and then set from code.

const PARKED = "data-parked-style";

/** Renames the style attributes of the tags in the text. Attribute values and text between the tags stay as they are. */
export function parkStyles(html: string): string {
    return html.replace(/<[a-z](?:"[^"]*"|'[^']*'|[^"'>])*>/gi, tag =>
        tag.replace(/("[^"]*"|'[^']*'|[\s/])(style(?=\s*=))?/gi, (_match, before: string, style?: string) => before + (style ? PARKED : "")));
}

/** Gives the renamed styles back. Styles set from code are allowed by the policy. */
export function restoreStyles(root: ParentNode): void {
    for (const element of root.querySelectorAll<HTMLElement>(`[${PARKED}]`)) {
        element.style.cssText = element.getAttribute(PARKED) ?? "";
        element.removeAttribute(PARKED);
    }
}

interface EditorClipboard {
    convertHTML(html: string): unknown;
    normalizeHTML(doc: Document): void;
}

/** Makes the editor keep the styles of the HTML that it gets from a quoted message or from the clipboard. */
export function keepStylesInEditor(clipboard: EditorClipboard): void {
    const convertHTML = clipboard.convertHTML.bind(clipboard);
    const normalizeHTML = clipboard.normalizeHTML.bind(clipboard);
    clipboard.convertHTML = html => convertHTML(parkStyles(html));
    clipboard.normalizeHTML = doc => {
        restoreStyles(doc);
        normalizeHTML(doc);
    };
}
