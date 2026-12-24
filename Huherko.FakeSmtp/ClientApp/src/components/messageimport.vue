<template>
    <el-dialog v-model="visible" title="Import messages" width="640px" append-to-body align-center destroy-on-close @closed="$emit('closed')">
        <template #header="{ titleId, titleClass }"><span :id="titleId" :class="titleClass">Import messages</span><helplink article="import-messages" /></template>
        <div class="messageimport">
            <p class="hint">
                Import Outlook (.msg) and standard (.eml) files, one or many. By default only you and administrators can see an
                imported message. Pick users or groups below to give them access too. Headers, sender, recipients, subject, date,
                body and attachments are kept.
            </p>
            <el-alert v-if="error" type="error" :title="error" show-icon :closable="false" />

            <el-form label-position="top" size="small" @submit.prevent>
                <el-form-item label="Files (.eml, .msg)">
                    <input ref="fileInput" type="file" multiple accept=".eml,.msg" class="fileinput" @change="onFiles" />
                    <div v-if="files.length" class="filelist">{{ files.length }} file(s) selected</div>
                </el-form-item>
                <el-form-item label="Also give access to users">
                    <el-select v-model="userIds" multiple filterable clearable collapse-tags-tooltip placeholder="Only me and administrators" style="width: 100%">
                        <el-option v-for="u in targets.users" :key="u.id" :label="u.userName" :value="u.id" />
                    </el-select>
                </el-form-item>
                <el-form-item label="Also give access to user groups">
                    <el-select v-model="groupIds" multiple filterable clearable collapse-tags-tooltip placeholder="None" style="width: 100%">
                        <el-option v-for="g in targets.groups" :key="g.id" :label="g.name" :value="g.id" />
                    </el-select>
                </el-form-item>
                <el-form-item label="Put it in my folder">
                    <el-select v-model="folder" clearable placeholder="Inbox" style="width: 100%">
                        <el-option v-for="f in folders" :key="f.id" :label="f.path" :value="f.path" />
                    </el-select>
                </el-form-item>
            </el-form>

            <div v-if="results.length" class="results">
                <div v-for="(r, i) in results" :key="i" :class="r.success ? 'ok' : 'bad'">
                    <el-icon v-if="r.success"><SuccessFilled /></el-icon>
                    <el-icon v-else><CircleCloseFilled /></el-icon>
                    {{ r.fileName }}: {{ r.success ? 'imported' : r.error }}
                </div>
            </div>
        </div>
        <template #footer>
            <el-button @click="visible = false">Close</el-button>
            <el-button type="primary" :disabled="files.length === 0" :loading="busy" @click="run">Import</el-button>
        </template>
    </el-dialog>
</template>

<script lang="ts">
    import { Component, Vue, toNative } from "vue-facing-decorator";
    import { ElNotification } from "element-plus";
    import MailFoldersController, { UserFolder } from "@/ApiClient/MailFoldersController";
    import MessageTransferController, { ImportFileResult, ImportTargets } from "@/ApiClient/MessageTransferController";

    @Component({ emits: ["closed", "imported"] })
    class MessageImport extends Vue {
        visible = true;
        busy = false;
        error = "";
        files: File[] = [];
        userIds: string[] = [];
        groupIds: number[] = [];
        folder: string | null = null;
        targets: ImportTargets = { users: [], groups: [] };
        folders: UserFolder[] = [];
        results: ImportFileResult[] = [];

        async mounted() {
            try {
                [this.targets, this.folders] = await Promise.all([new MessageTransferController().targets(), new MailFoldersController().list()]);
            } catch (e: any) {
                this.error = e?.response?.data?.title || e?.message || "Could not load users and groups.";
            }
        }

        onFiles(event: Event) {
            this.files = Array.from((event.target as HTMLInputElement).files ?? []);
            this.results = [];
        }

        async run() {
            this.busy = true;
            this.error = "";
            try {
                const response = await new MessageTransferController().import(this.files, this.userIds, this.groupIds, this.folder);
                this.results = response.results;
                if (response.imported > 0) {
                    this.$emit("imported");
                }
                if (response.failed === 0) {
                    ElNotification.success({ title: "Import", message: `Imported ${response.imported} message(s).` });
                }
            } catch (e: any) {
                this.error = e?.response?.data?.title || e?.message || "Import failed.";
            } finally {
                this.busy = false;
            }
        }
    }

    export default toNative(MessageImport);
</script>

<style scoped>
    .hint { color: var(--el-text-color-secondary); font-size: 12px; margin-top: 0; }
    .filelist { font-size: 12px; margin-left: 8px; }
    .results { margin-top: 8px; font-size: 13px; }
    .results .ok { color: var(--el-color-success); }
    .results .bad { color: var(--el-color-danger); }
</style>
