/**
 * Addresses of the wiki before it was split into articles (six long pages: #/wiki/user?section=searching). Old links in
 * mails, tickets and bookmarks keep working. The keys are frozen: do not add new ones, only correct the targets.
 * "" is the page without a section; a value is "article" or "article#section".
 */
export const legacyPages: Record<string, Record<string, string>> = {};

export function resolveLegacy(page: string, section: string): { article: string; section: string } | null {
    const map = Object.hasOwn(legacyPages, page) ? legacyPages[page] : null;
    if (!map) { return null; }
    const [article, target = ""] = (Object.hasOwn(map, section) ? map[section] : map[""]).split("#");
    return { article, section: target };
}
