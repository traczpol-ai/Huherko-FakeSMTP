/**
 * Security audit 2026-12 (SA-006): the e-mail compatibility check parses CSS taken from received (untrusted) messages with
 * css-what / doiuse-email. Extremely deep selector nesting makes those parsers recurse until the call stack overflows.
 * The overflow is caught in the worker, but the check is skipped cheaply here first.
 */
export const MAX_NESTING_DEPTH = 64;

/** Deepest nesting of round brackets in the text (selectors such as :not(:is(...)) nest this way). */
export function maxBracketDepth(text: string): number {
    let depth = 0;
    let max = 0;
    for (let i = 0; i < text.length; i++) {
        const c = text.charCodeAt(i);
        if (c === 40 /* ( */) {
            depth++;
            if (depth > max) max = depth;
        } else if (c === 41 /* ) */ && depth > 0) {
            depth--;
        }
    }
    return max;
}

/** Returns a reason when the HTML must not be given to the compatibility parser, otherwise null. */
export function compatibilityCheckRefusal(html: string): string | null {
    return maxBracketDepth(html) > MAX_NESTING_DEPTH
        ? `Compatibility check skipped: CSS nesting deeper than ${MAX_NESTING_DEPTH} levels`
        : null;
}
