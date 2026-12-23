<template>
    <div class="wikiloaderror">
        <el-alert id="wiki-load-error" type="error" show-icon :closable="false" title="The wiki could not be loaded">
            The server may be stopped, or it was updated while this page was open. Reload the page to try again.
            <div><el-button size="small" @click="reload">Reload the page</el-button></div>
        </el-alert>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";

    /** Shown when the file with the wiki cannot be fetched (server stopped, or replaced by an update). */
    export default defineComponent({
        name: "WikiLoadError",
        methods: { reload() { window.location.reload(); } },
    });
</script>

<style scoped>
    .wikiloaderror { padding: 16px; }
</style>
