<template>
    <router-link :to="{ path: '/wiki/' + article, query: section ? { section } : {} }" class="helplink" title="Open the Wiki article about this function" aria-label="Help" target="_blank">?</router-link>
</template>

<script lang="ts">
    import { defineComponent } from "vue";

    /** Contextual help: a small link to an article of the built-in wiki. tests/wikiCoverage.test.ts checks that the article exists. */
    export default defineComponent({
        name: "HelpLink",
        props: {
            article: { type: String, required: true },
            section: { type: String, default: "" },
        },
    });
</script>

<style scoped>
    .helplink { display: inline-block; width: 18px; height: 18px; line-height: 18px; text-align: center; border-radius: 50%; border: 1px solid var(--el-border-color); font-size: 12px; text-decoration: none; color: var(--el-text-color-secondary); margin-left: 6px; }
    .helplink:hover { color: var(--el-color-primary); border-color: var(--el-color-primary); }
</style>
