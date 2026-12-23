<template>
    <div class="wiki" ref="root" @keydown="onKeydown">
        <div class="wiki-bar">
            <el-button size="small" icon="Menu" class="wiki-menu-button" :aria-expanded="menuOpen" aria-controls="wiki-nav" @click="menuOpen = !menuOpen">Contents</el-button>
            <span class="wiki-bar-title">{{ current ? current.title : "Wiki" }}</span>
        </div>
        <nav id="wiki-nav" class="wiki-nav" :class="{ open: menuOpen }" aria-label="Wiki">
            <el-input v-model="search" placeholder="Search the wiki" clearable id="wiki-search" aria-label="Search the wiki" prefix-icon="Search" />
            <div v-if="searching" class="wiki-results" id="wiki-results">
                <p class="wiki-result-count" role="status">
                    <template v-if="found.results.length === 0">No results for "{{ search.trim() }}". Try another word, a setting name such as <code>MaxMessageSize</code> or a part of an error message.</template>
                    <template v-else-if="found.corrected">No exact match. Results for "{{ found.corrected }}":</template>
                    <template v-else>{{ found.results.length }} result{{ found.results.length === 1 ? "" : "s" }}</template>
                </p>
                <router-link v-for="(r, i) in found.results" :key="r.article + '#' + r.id" :to="target(r.article, r.id)" class="wiki-result" :class="{ selected: i === selected }" @click="followed(r.article, r.id)">
                    <strong>{{ r.title }}</strong><span v-if="r.heading"> › {{ r.heading }}</span>
                    <span class="wiki-snippet">{{ r.snippet }}</span>
                </router-link>
            </div>
            <template v-else>
                <router-link to="/wiki" class="wiki-nav-home" :class="{ active: !slug }" @click="followed('', '')">Wiki home</router-link>
                <details v-for="c in menu" :key="c.id" class="wiki-nav-category" :open="c.id === openCategory" :data-category="c.id">
                    <summary>{{ c.title }}</summary>
                    <router-link v-for="a in c.articles" :key="a.slug" :to="target(a.slug, '')" :class="{ active: a.slug === slug }" :aria-current="a.slug === slug ? 'page' : undefined" @click="followed(a.slug, '')">{{ a.title }}</router-link>
                </details>
            </template>
        </nav>
        <main class="wiki-body" ref="body" tabindex="-1" @click="onContentClick">
            <div v-if="!accountLoaded" class="wiki-article" v-loading="true"></div>
            <div v-else-if="!slug" class="wiki-article" id="wiki-home">
                <h1>{{ productName }} documentation</h1>
                <p>Everything the program can do, how to set it up and how to solve problems. This wiki is part of the program and works without internet access.</p>
                <p v-if="!isAdministrator" class="wiki-muted">Articles for administrators are not listed for your account.</p>
                <div class="wiki-cards">
                    <section v-for="c in menu" :key="c.id" class="wiki-card">
                        <h2>{{ c.title }}</h2>
                        <p>{{ c.summary }}</p>
                        <ul><li v-for="a in c.articles" :key="a.slug"><router-link :to="target(a.slug, '')">{{ a.title }}</router-link></li></ul>
                    </section>
                </div>
            </div>
            <div v-else-if="!current" class="wiki-article" id="wiki-not-found">
                <h1>Article not found</h1>
                <p>There is no article with the address <code>{{ slug }}</code>. It may have been renamed. Use the search or go to the <router-link to="/wiki">wiki home page</router-link>.</p>
            </div>
            <div v-else-if="denied" class="wiki-article" id="wiki-admin-only">
                <h1>{{ current.title }}</h1>
                <el-alert type="warning" show-icon :closable="false" title="This article is only shown to administrators." />
                <p><router-link to="/wiki">Wiki home page</router-link></p>
            </div>
            <article v-else class="wiki-article" :data-article="slug">
                <nav class="wiki-breadcrumbs" aria-label="Breadcrumbs">
                    <router-link to="/wiki">Wiki</router-link> › <a href="#/wiki" @click.prevent="showCategory(current.category)">{{ categoryTitle }}</a> › <span aria-current="page">{{ current.title }}</span>
                </nav>
                <h1>{{ current.title }}</h1>
                <p class="wiki-summary">{{ current.summary }}</p>
                <dl v-if="current.where || current.access" class="wiki-facts">
                    <template v-if="current.where"><dt>Where</dt><dd>{{ current.where }}</dd></template>
                    <template v-if="current.access"><dt>Who can use it</dt><dd>{{ current.access }}</dd></template>
                    <template v-if="current.requires"><dt>Depends on</dt><dd>{{ current.requires }}</dd></template>
                    <template v-if="current.status"><dt>Status</dt><dd><el-tag size="small" :type="statusType" class="wiki-status">{{ statusLabel }}</el-tag> {{ current.statusNote }}</dd></template>
                </dl>
                <details v-if="toc.length > 1" class="wiki-toc-inline"><summary>On this page</summary>
                    <router-link v-for="h in toc" :key="h.id" :to="target(slug, h.id)" :class="'wiki-toc-' + h.level" @click="followed(slug, h.id)">{{ h.text }}</router-link>
                </details>
                <!-- renderMarkdown() escapes all text and allows only its own tags, local images and an allow-list of links. -->
                <div class="wiki-content" ref="content" v-html="rendered.html"></div>
                <section v-if="related.length" class="wiki-related">
                    <h2>Related articles</h2>
                    <ul><li v-for="a in related" :key="a.slug"><router-link :to="target(a.slug, '')">{{ a.title }}</router-link>: {{ a.summary }}</li></ul>
                </section>
                <nav class="wiki-pager" aria-label="Previous and next article">
                    <router-link v-if="around.previous" :to="target(around.previous.slug, '')" class="wiki-previous">‹ {{ around.previous.title }}</router-link>
                    <span v-else></span>
                    <router-link v-if="around.next" :to="target(around.next.slug, '')" class="wiki-next">{{ around.next.title }} ›</router-link>
                </nav>
            </article>
        </main>
        <aside v-if="accountLoaded && current && !denied && toc.length > 1" class="wiki-toc" aria-label="On this page">
            <strong>On this page</strong>
            <router-link v-for="h in toc" :key="h.id" :to="target(slug, h.id)" :class="'wiki-toc-' + h.level" @click="followed(slug, h.id)">{{ h.text }}</router-link>
        </aside>
    </div>
</template>

<script lang="ts">
    import { defineComponent, nextTick } from "vue";
    import { renderMarkdown, WikiHeading } from "@/wiki/markdown";
    import { categories, neighbours, WikiArticle } from "@/wiki/catalog";
    import { articles, searchIndex } from "@/wiki/content";
    import { resolveLegacy } from "@/wiki/legacy";
    import { searchWiki, WikiSearchResult } from "@/wiki/search";
    import { getAccount } from "@/AccountState";
    import branding from "@/branding";

    interface MenuCategory { id: string; title: string; summary: string; articles: WikiArticle[]; }

    /** The built-in wiki. Its text is part of the program, so it works offline and never asks the server for anything. */
    export default defineComponent({
        name: "WikiPage",
        data() {
            return { search: "", selected: -1, menuOpen: false, openCategory: "", isAdministrator: false, accountLoaded: false };
        },
        computed: {
            productName(): string { return branding.productName; },
            slug(): string { return String(this.$route.params.article ?? ""); },
            section(): string { return typeof this.$route.query.section === "string" ? this.$route.query.section : ""; },
            visible(): WikiArticle[] { return articles.filter(a => this.isAdministrator || !a.admin); },
            menu(): MenuCategory[] {
                return categories.map(c => ({ ...c, articles: this.visible.filter(a => a.category === c.id) })).filter(c => c.articles.length > 0);
            },
            current(): WikiArticle | null { return articles.find(a => a.slug === this.slug) ?? null; },
            denied(): boolean { return !!this.current?.admin && !this.isAdministrator; },
            categoryTitle(): string { return categories.find(c => c.id === this.current?.category)?.title ?? ""; },
            rendered(): { html: string; headings: WikiHeading[] } {
                return this.current && !this.denied ? renderMarkdown(this.current.text, { article: this.current.slug }) : { html: "", headings: [] };
            },
            toc(): WikiHeading[] { return this.rendered.headings.filter(h => h.level <= (this.rendered.headings.length > 40 ? 2 : 3)); },
            around(): { previous: WikiArticle | null; next: WikiArticle | null } { return neighbours(this.visible, this.slug); },
            related(): WikiArticle[] {
                return (this.current?.related ?? []).map(s => this.visible.find(a => a.slug === s)).filter((a): a is WikiArticle => !!a);
            },
            statusLabel(): string {
                return { "verified": "Verified by automated tests", "partly-verified": "Partly verified", "not-verified": "Not verified", "deprecated": "Deprecated" }[this.current?.status || "verified"];
            },
            statusType(): "success" | "warning" | "danger" {
                return ({ "verified": "success", "partly-verified": "warning", "not-verified": "warning", "deprecated": "danger" } as const)[this.current?.status || "verified"];
            },
            searching(): boolean { return this.search.trim().length >= 2; },
            found(): { results: WikiSearchResult[]; corrected: string } {
                return this.searching ? searchWiki(searchIndex(this.isAdministrator), this.search) : { results: [], corrected: "" };
            },
        },
        watch: {
            "$route.fullPath"() { if (this.$route.path.startsWith("/wiki")) { this.show(); } },
            search() { this.selected = -1; },
        },
        async mounted() {
            // A failed account request must not keep the documentation closed; only the administrator articles stay hidden.
            try { this.isAdministrator = (await getAccount()).isAdministrator; } catch { this.isAdministrator = false; }
            this.accountLoaded = true;
            this.show();
        },
        methods: {
            target(article: string, section: string): { path: string; query: Record<string, string> } {
                return { path: article ? "/wiki/" + article : "/wiki", query: section ? { section } : {} };
            },
            async show() {
                const old = resolveLegacy(this.slug, this.section);
                if (old) { await this.$router.replace(this.target(old.article, old.section)); return; }
                this.openCategory = this.current?.category ?? "";
                await nextTick();
                this.scrollToSection();
            },
            /** A link to the address that is already open does not change the route, so it has to scroll by itself. */
            followed(article: string, section: string) {
                this.menuOpen = false;
                if (article === this.slug && section === this.section) { this.scrollToSection(); }
            },
            scrollToSection() {
                const body = this.$refs.body as HTMLElement | undefined;
                const content = this.$refs.content as HTMLElement | undefined;
                const heading = this.section && content ? content.querySelector(`[id="${CSS.escape(this.section)}"]`) : null;
                if (heading) { heading.scrollIntoView({ block: "start" }); } else if (body) { body.scrollTop = 0; }
            },
            async showCategory(id: string) {
                this.search = "";
                this.menuOpen = true;
                this.openCategory = id;
                await nextTick();
                const details = (this.$refs.root as HTMLElement).querySelector<HTMLDetailsElement>(`[data-category="${id}"]`);
                if (details) { details.open = true; details.scrollIntoView({ block: "nearest" }); details.querySelector("summary")?.focus(); }
            },
            async onContentClick(e: MouseEvent) {
                const element = e.target as HTMLElement;
                const link = element.closest<HTMLAnchorElement>("a[href^='#/wiki']");
                if (link && link.getAttribute("href") === "#" + this.$route.fullPath) { this.scrollToSection(); }
                const button = element.closest<HTMLButtonElement>("button.wiki-copy");
                if (button) {
                    const code = button.parentElement?.querySelector("code")?.textContent ?? "";
                    // navigator.clipboard exists only over HTTPS and on localhost.
                    try { await navigator.clipboard.writeText(code); button.textContent = "Copied"; } catch { button.textContent = "Select and copy"; }
                    window.setTimeout(() => { button.textContent = "Copy"; }, 2000);
                }
            },
            onKeydown(e: KeyboardEvent) {
                if (!this.searching || (e.target as HTMLElement).id !== "wiki-search") { return; }
                const count = this.found.results.length;
                if ((e.key === "ArrowDown" || e.key === "ArrowUp") && count) {
                    e.preventDefault();
                    this.selected = (this.selected + (e.key === "ArrowDown" ? 1 : -1) + count) % count;
                } else if (e.key === "Enter" && count) {
                    const r = this.found.results[Math.max(this.selected, 0)];
                    this.followed(r.article, r.id);
                    this.$router.push(this.target(r.article, r.id));
                } else if (e.key === "Escape") {
                    this.search = "";
                }
            },
        },
    });
</script>

<style scoped>
    .wiki { display: flex; height: 100%; min-height: 0; flex: 1; container-type: inline-size; color: var(--el-text-color-primary); }
    .wiki a { color: var(--el-color-primary); text-decoration: none; }
    .wiki a:hover { text-decoration: underline; }
    .wiki a:focus-visible, .wiki summary:focus-visible { outline: 2px solid var(--el-color-primary); outline-offset: 2px; }
    .wiki-bar { display: none; }
    .wiki-nav { flex: 0 0 270px; padding: 12px; border-right: 1px solid var(--el-border-color); overflow: auto; box-sizing: border-box; }
    .wiki-nav a { display: block; padding: 4px 8px; border-radius: 4px; color: var(--el-text-color-regular); font-size: 0.93em; }
    .wiki-nav a.active { background: var(--el-color-primary-light-9); color: var(--el-color-primary); font-weight: 600; }
    .wiki-nav-home { margin-top: 10px; }
    .wiki-nav-category summary { cursor: pointer; padding: 6px 4px; font-weight: 600; font-size: 0.95em; }
    .wiki-nav-category a { margin-left: 12px; }
    .wiki-results { margin-top: 8px; font-size: 0.93em; }
    .wiki-result-count { color: var(--el-text-color-secondary); margin: 4px 0; }
    .wiki-nav a.wiki-result { padding: 6px 8px; overflow-wrap: anywhere; }
    .wiki-nav a.wiki-result.selected { background: var(--el-fill-color); }
    .wiki-snippet { display: block; color: var(--el-text-color-secondary); font-size: 0.88em; }
    .wiki-body { flex: 1; min-width: 0; overflow: auto; padding: 16px 32px 48px; outline: none; }
    .wiki-article { max-width: 900px; min-height: 80px; line-height: 1.6; overflow-wrap: break-word; }
    .wiki-article h1 { margin: 4px 0 8px; line-height: 1.25; }
    .wiki-breadcrumbs { font-size: 0.88em; color: var(--el-text-color-secondary); }
    .wiki-summary { font-size: 1.08em; color: var(--el-text-color-regular); }
    .wiki-muted { color: var(--el-text-color-secondary); }
    .wiki-facts { display: grid; grid-template-columns: max-content 1fr; gap: 4px 16px; padding: 10px 14px; margin: 12px 0; background: var(--el-fill-color-light); border-radius: 6px; }
    .wiki-facts dt { font-weight: 600; }
    .wiki-facts dd { margin: 0; min-width: 0; }
    .wiki-cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(250px, 1fr)); gap: 14px; }
    .wiki-card { border: 1px solid var(--el-border-color); border-radius: 6px; padding: 10px 14px; }
    .wiki-card h2 { margin: 4px 0; font-size: 1.1em; }
    .wiki-card p { margin: 4px 0; color: var(--el-text-color-secondary); font-size: 0.92em; }
    .wiki-card ul { padding-left: 18px; margin: 6px 0; }
    .wiki-toc { flex: 0 0 210px; padding: 20px 12px; overflow: auto; font-size: 0.88em; box-sizing: border-box; }
    .wiki-toc a, .wiki-toc-inline a { display: block; padding: 3px 0; color: var(--el-text-color-regular); }
    .wiki-toc a.wiki-toc-3, .wiki-toc-inline a.wiki-toc-3 { padding-left: 12px; }
    .wiki-toc-inline { display: none; border: 1px solid var(--el-border-color); border-radius: 6px; padding: 6px 12px; }
    .wiki-toc-inline summary { cursor: pointer; font-weight: 600; }
    .wiki-related { border-top: 1px solid var(--el-border-color); margin-top: 28px; }
    .wiki-related h2 { font-size: 1.1em; }
    .wiki-pager { display: flex; justify-content: space-between; gap: 16px; margin-top: 20px; }
    .wiki-content :deep(h2) { margin-top: 1.6em; padding-bottom: 4px; border-bottom: 1px solid var(--el-border-color-lighter); }
    .wiki-content :deep(h1), .wiki-content :deep(h2), .wiki-content :deep(h3), .wiki-content :deep(h4) { scroll-margin-top: 8px; line-height: 1.3; }
    .wiki-content :deep(.wiki-anchor) { opacity: 0; font-weight: 400; }
    .wiki-content :deep(:is(h2, h3, h4):hover .wiki-anchor), .wiki-content :deep(.wiki-anchor:focus) { opacity: 1; }
    .wiki-content :deep(code) { background: var(--el-fill-color-light); padding: 1px 4px; border-radius: 3px; font-size: 0.92em; overflow-wrap: anywhere; }
    .wiki-content :deep(td code) { overflow-wrap: break-word; }
    .wiki-content :deep(a) { color: var(--el-color-primary); }
    .wiki-content :deep(.wiki-code) { position: relative; margin: 10px 0; }
    .wiki-content :deep(pre) { background: var(--el-fill-color-light); border: 1px solid var(--el-border-color-lighter); padding: 12px; margin: 0; overflow: auto; border-radius: 6px; line-height: 1.45; }
    .wiki-content :deep(pre code) { padding: 0; background: none; overflow-wrap: normal; }
    .wiki-content :deep(.wiki-copy) { position: absolute; top: 6px; right: 6px; font-size: 12px; cursor: pointer; color: var(--el-text-color-regular); background: var(--el-bg-color); border: 1px solid var(--el-border-color); border-radius: 4px; padding: 2px 8px; }
    .wiki-content :deep(.wiki-table) { overflow-x: auto; margin: 10px 0; }
    .wiki-content :deep(table) { border-collapse: collapse; }
    .wiki-content :deep(th), .wiki-content :deep(td) { border: 1px solid var(--el-border-color); padding: 5px 9px; text-align: left; vertical-align: top; min-width: 70px; }
    .wiki-content :deep(th) { background: var(--el-fill-color-light); }
    .wiki-content :deep(.wiki-img) { display: block; box-sizing: border-box; width: 100%; height: auto; border: 1px solid var(--el-border-color); margin: 10px 0; }
    .wiki-content :deep(.wiki-callout) { border-left: 4px solid var(--el-color-info); background: var(--el-fill-color-light); border-radius: 4px; padding: 8px 14px; margin: 12px 0; }
    .wiki-content :deep(.wiki-callout p) { margin: 4px 0; }
    .wiki-content :deep(.wiki-callout-title) { font-weight: 600; }
    .wiki-content :deep(.wiki-callout-tip) { border-left-color: var(--el-color-success); }
    .wiki-content :deep(.wiki-callout-warning) { border-left-color: var(--el-color-danger); }
    /* The width that counts is that of the wiki, not of the window. */
    @container (max-width: 1150px) {
        .wiki-toc { display: none; }
        .wiki-toc-inline { display: block; }
    }
    @media (max-width: 760px) {
        .wiki { flex-direction: column; }
        .wiki-bar { display: flex; align-items: center; gap: 10px; padding: 6px 10px; border-bottom: 1px solid var(--el-border-color); }
        .wiki-bar-title { font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .wiki-nav { display: none; flex: 0 1 auto; max-height: 65%; border-right: none; border-bottom: 1px solid var(--el-border-color); }
        .wiki-nav.open { display: block; }
        .wiki-body { padding: 12px 12px 40px; }
        .wiki-facts { grid-template-columns: 1fr; gap: 0; }
        .wiki-facts dd { margin-bottom: 6px; }
    }
</style>
