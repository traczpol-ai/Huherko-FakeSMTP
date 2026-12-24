<template>
    <el-dialog v-model="visible" title="Mail folders" width="520px" append-to-body align-center destroy-on-close @closed="$emit('closed')">
        <template #header="{ titleId, titleClass }"><span :id="titleId" :class="titleClass">Mail folders</span><helplink article="folders" /></template>
        <div class="mailfolders">
            <p class="hint">
                Folders are yours alone. Moving or deleting a message here never changes what other users see.
            </p>
            <el-alert v-if="error" type="error" :title="error" show-icon :closable="false" />
            <div v-for="folder in folders" :key="folder.id" class="folder-row" :style="{ paddingLeft: folder.depth * 18 + 'px' }">
                <span class="folder-name">{{ folder.name }}</span>
                <el-tag v-if="folder.isSystem" size="small" type="info">system</el-tag>
                <span class="folder-actions" v-if="!folder.isSystem">
                    <el-button size="small" icon="Edit" title="Rename" @click="rename(folder)" />
                    <el-button size="small" icon="Delete" title="Delete folder (messages go to Deleted Items)" @click="remove(folder)" />
                </span>
                <el-button size="small" icon="Plus" title="New subfolder" class="add-sub" @click="create(folder)" />
            </div>
            <el-button class="add-root" icon="Plus" @click="create(null)">New folder</el-button>
        </div>
    </el-dialog>
</template>

<script lang="ts">
    import { Component, Vue, toNative } from "vue-facing-decorator";
    import { ElMessageBox, ElNotification } from "element-plus";
    import MailFoldersController, { UserFolder } from "@/ApiClient/MailFoldersController";

    @Component({ emits: ["closed", "changed"] })
    class MailFolders extends Vue {
        visible = true;
        folders: UserFolder[] = [];
        error = "";

        async mounted() {
            await this.load();
        }

        async load() {
            try {
                this.folders = await new MailFoldersController().list();
            } catch (e: any) {
                this.error = e?.response?.data?.title || e?.message || "Could not load folders.";
            }
        }

        async create(parent: UserFolder | null) {
            try {
                const { value } = await ElMessageBox.prompt(parent ? `Subfolder of "${parent.path}"` : "Folder name", "New folder",
                    { confirmButtonText: "Create", cancelButtonText: "Cancel", inputPattern: /\S/, inputErrorMessage: "Name is required" });
                await new MailFoldersController().create(value, parent?.id ?? null);
                await this.changed();
            } catch (e: any) {
                this.report(e);
            }
        }

        async rename(folder: UserFolder) {
            try {
                const { value } = await ElMessageBox.prompt("New name", "Rename folder",
                    { confirmButtonText: "Rename", cancelButtonText: "Cancel", inputValue: folder.name, inputPattern: /\S/, inputErrorMessage: "Name is required" });
                await new MailFoldersController().update(folder.id, value, null, false);
                await this.changed();
            } catch (e: any) {
                this.report(e);
            }
        }

        async remove(folder: UserFolder) {
            try {
                await ElMessageBox.confirm(`Delete folder "${folder.path}" and its subfolders? Messages in them move to Deleted Items.`, "Delete folder",
                    { confirmButtonText: "Delete", cancelButtonText: "Cancel", type: "warning" });
                await new MailFoldersController().remove(folder.id);
                await this.changed();
            } catch (e: any) {
                this.report(e);
            }
        }

        private async changed() {
            await this.load();
            this.$emit("changed");
        }

        private report(e: any) {
            if (e === "cancel" || e === "close" || e?.action) {
                return;
            }

            ElNotification.error({ title: "Folders", message: e?.response?.data?.title || e?.message || "Operation failed." });
        }
    }

    export default toNative(MailFolders);
</script>

<style scoped>
    .hint { color: var(--el-text-color-secondary); font-size: 12px; margin-top: 0; }
    .folder-row { display: flex; align-items: center; gap: 8px; padding: 4px 0; }
    .folder-name { flex: 0 1 auto; }
    .folder-actions { margin-left: auto; }
    .add-sub { margin-left: auto; }
    .folder-actions + .add-sub { margin-left: 0; }
    .add-root { margin-top: 12px; }
</style>
