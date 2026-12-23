/** Loads the articles into the bundle. Only the wiki page imports this file, so the text stays out of the start-up code. */
import { buildCatalog, withChangelog } from "./catalog";
import { buildIndex } from "./search";
import changelog from "../../../../CHANGELOG.md?raw";

const files = import.meta.glob<string>("./articles/*/*.md", { query: "?raw", import: "default", eager: true });

export const articles = buildCatalog(files).map(a => a.slug === "changelog" ? withChangelog(a, changelog) : a);

const indexes = new Map<boolean, ReturnType<typeof buildIndex>>();

export function searchIndex(isAdministrator: boolean): ReturnType<typeof buildIndex> {
    let index = indexes.get(isAdministrator);
    if (!index) {
        index = buildIndex(articles.filter(a => isAdministrator || !a.admin));
        indexes.set(isAdministrator, index);
    }
    return index;
}
