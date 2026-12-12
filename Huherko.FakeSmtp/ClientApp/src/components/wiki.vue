<template>
    <div class="wiki">
        <div class="wiki-nav">
            <el-button link icon="Back" @click="$router.push('/')">Back to messages</el-button>
            <div class="wiki-pages">
                <router-link to="/wiki/user" :class="{ active: page === 'user' }">User guide</router-link>
                <router-link v-if="isAdministrator" to="/wiki/admin" :class="{ active: page === 'admin' }">Administrator guide</router-link>
                <router-link to="/wiki/api" :class="{ active: page === 'api' }">API guide</router-link>
                <router-link to="/api-browser">API browser</router-link>
            </div>
            <el-input v-model="filter" size="small" placeholder="Filter sections" clearable class="wiki-filter" />
            <ul class="wiki-toc">
                <li v-for="h in visibleHeadings" :key="h.id" :style="{ paddingLeft: (h.level - 1) * 12 + 'px' }">
                    <a href="#" @click.prevent="scrollTo(h.id)">{{ h.text }}</a>
                </li>
            </ul>
        </div>
        <div class="wiki-body">
            <el-alert v-if="denied" type="warning" show-icon :closable="false" title="The administrator guide is only shown to administrators." />
            <div v-else ref="content" class="wiki-content" v-html="rendered.html"></div>
        </div>
    </div>
</template>

<script lang="ts">
    import { defineComponent, nextTick } from "vue";
    import { renderMarkdown } from "@/wiki/markdown";
    import userGuide from "@/wiki/user.md?raw";
    import adminGuide from "@/wiki/admin.md?raw";
    import apiGuide from "@/wiki/api.md?raw";
    import { getAccount } from "@/AccountState";

    const pages: Record<string, string> = { user: userGuide, admin: adminGuide, api: apiGuide };

    /** Local wiki (content bundled with the application, English). */
    export default defineComponent({
        name: "WikiPage",
        data() {
            return { filter: "", isAdministrator: false };
        },
        computed: {
            page(): string { return String(this.$route.params.page || "user"); },
            denied(): boolean { return this.page === "admin" && !this.isAdministrator; },
            rendered(): { html: string; headings: { id: string; text: string; level: number }[] } {
                return renderMarkdown(pages[this.page] ?? "");
            },
            visibleHeadings(): { id: string; text: string; level: number }[] {
                const f = this.filter.trim().toLowerCase();
                return this.rendered.headings.filter(h => !f || h.text.toLowerCase().includes(f));
            },
        },
        watch: {
            "$route.fullPath"() { this.jumpToSection(); },
        },
        async mounted() {
            this.isAdministrator = (await getAccount()).isAdministrator;
            this.jumpToSection();
        },
        methods: {
            async jumpToSection() {
                await nextTick();
                const section = this.$route.query.section;
                if (typeof section === "string" && section) { this.scrollTo(section); }
            },
            scrollTo(id: string) {
                document.getElementById(id)?.scrollIntoView({ behavior: "smooth", block: "start" });
            },
        },
    });
</script>

<style scoped>
    .wiki { display: flex; height: 100vh; }
    .wiki-nav { width: 280px; flex: 0 0 280px; padding: 12px; border-right: 1px solid var(--el-border-color); overflow: auto; }
    .wiki-pages { display: flex; flex-direction: column; gap: 4px; margin: 12px 0; }
    .wiki-pages a { text-decoration: none; padding: 2px 6px; border-radius: 4px; color: var(--el-text-color-primary); }
    .wiki-pages a.active { background: var(--el-color-primary-light-9); font-weight: 600; }
    .wiki-filter { margin-bottom: 8px; }
    .wiki-toc { list-style: none; padding: 0; margin: 0; font-size: 0.9em; }
    .wiki-toc a { text-decoration: none; color: var(--el-text-color-regular); display: block; padding: 2px 0; }
    .wiki-body { flex: 1; overflow: auto; padding: 16px 32px; }
    .wiki-content { max-width: 900px; line-height: 1.55; }
    .wiki-content :deep(pre) { background: var(--el-fill-color-light); padding: 10px; overflow: auto; border-radius: 4px; }
    .wiki-content :deep(code) { background: var(--el-fill-color-light); padding: 0 4px; border-radius: 3px; }
    .wiki-content :deep(pre code) { padding: 0; background: none; }
    .wiki-content :deep(table) { border-collapse: collapse; margin: 8px 0; }
    .wiki-content :deep(th), .wiki-content :deep(td) { border: 1px solid var(--el-border-color); padding: 4px 8px; text-align: left; }
    .wiki-content :deep(.wiki-img) { max-width: 100%; border: 1px solid var(--el-border-color); margin: 8px 0; }
</style>
