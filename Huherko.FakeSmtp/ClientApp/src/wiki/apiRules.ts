/** Pure rules of the API browser, kept apart from the component so that they can be unit-tested. */

/** Bodies of these endpoints can hold passwords or tokens, so they are never written to history or saved requests. */
export const sensitivePath = /\/(account|password|tokens?|login|entra)\b/i;

export function isSensitivePath(path: string): boolean {
    return sensitivePath.test(path);
}

export interface UrlParam { name: string; }

/** Builds a relative URL ("api/...") for an operation; returns null for anything that could leave this server or is incomplete. */
export function buildRelativeUrl(path: string, pathParams: UrlParam[], queryParams: UrlParam[], pathValues: Record<string, string>, queryValues: Record<string, string>): string | null {
    let result = path;
    for (const p of pathParams) {
        const v = (pathValues[p.name] ?? "").trim();
        if (!v) { return null; }
        result = result.split("{" + p.name + "}").join(encodeURIComponent(v));
    }
    if (!/^\/api\/[\w\-./%]*$/.test(result) || result.includes("..")) { return null; }
    const query = new URLSearchParams();
    for (const p of queryParams) {
        const v = (queryValues[p.name] ?? "").trim();
        if (v) { query.set(p.name, v); }
    }
    const qs = query.toString();
    return result.replace(/^\//, "") + (qs ? "?" + qs : "");
}
