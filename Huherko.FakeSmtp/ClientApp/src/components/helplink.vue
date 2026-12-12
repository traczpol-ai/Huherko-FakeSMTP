<template>
    <router-link :to="{ path: '/wiki/' + page, query: section ? { section } : {} }" class="helplink" title="Open the help page for this feature" target="_blank">?</router-link>
</template>

<script lang="ts">
    import { defineComponent } from "vue";

    /** Contextual help: a small link to a section of the built-in wiki. */
    export default defineComponent({
        name: "HelpLink",
        props: {
            page: { type: String, default: "user" },
            section: { type: String, default: "" },
        },
    });
</script>

<style scoped>
    .helplink { display: inline-block; width: 18px; height: 18px; line-height: 18px; text-align: center; border-radius: 50%; border: 1px solid var(--el-border-color); font-size: 12px; text-decoration: none; color: var(--el-text-color-secondary); margin-left: 6px; }
    .helplink:hover { color: var(--el-color-primary); border-color: var(--el-color-primary); }
</style>
