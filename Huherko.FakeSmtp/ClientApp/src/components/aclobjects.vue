<template>
    <component :is="embedded ? 'div' : 'el-dialog'" v-bind="rootProps" @update:model-value="$emit('update:modelValue', $event)" @open="refresh">
        <p class="ao-hint">
            A named list of IP addresses and CIDR ranges, e-mail addresses or domains. Use it in access rules as <code>$name</code>
            (for example <code>RECIPIENT_EMAIL = $staff</code>); a change of the list applies to every rule that uses it at the next request.
        </p>
        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon :closable="false" class="ao-error" :title="e" />
        <div class="ao-toolbar">
            <el-button id="aclobjects-new" type="primary" icon="Plus" @click="openEditor(null)">New group</el-button>
            <helplink article="object-groups" />
        </div>
        <el-table id="aclobjects-table" :data="groups" v-loading="loading" stripe empty-text="No object groups">
            <el-table-column label="Name" min-width="140">
                <template #default="scope">
                    <strong>${{ scope.row.name }}</strong>
                    <div class="ao-desc" v-if="scope.row.description">{{ scope.row.description }}</div>
                </template>
            </el-table-column>
            <el-table-column label="Kind" width="90" prop="kind" />
            <el-table-column label="Entries" width="90" prop="entryCount" />
            <el-table-column label="Used by rules" width="120" prop="usedByRules" />
            <el-table-column label="" width="150">
                <template #default="scope">
                    <el-button size="small" class="ao-edit" @click="openEditor(scope.row)">Edit</el-button>
                    <el-button size="small" type="danger" class="ao-delete" @click="remove(scope.row)">Delete</el-button>
                </template>
            </el-table-column>
        </el-table>

        <el-dialog v-model="editorVisible" :title="editing ? `Edit group $${editing.name}` : 'New object group'" width="520px" append-to-body destroy-on-close>
            <el-alert v-for="(e, i) in dialogErrors" :key="i" type="error" show-icon :closable="false" class="ao-error" :title="e" />
            <el-form label-position="top" @submit.prevent="save">
                <el-form-item label="Name" for="ao-name">
                    <el-input id="ao-name" v-model="form.name" maxlength="100" autocomplete="off" />
                </el-form-item>
                <el-form-item label="Description" for="ao-description">
                    <el-input id="ao-description" v-model="form.description" maxlength="500" autocomplete="off" />
                </el-form-item>
                <el-form-item label="Kind">
                    <el-radio-group id="ao-kind" v-model="form.kind" :disabled="!!editing">
                        <el-radio value="Email">E-mail addresses</el-radio>
                        <el-radio value="Domain">Domains</el-radio>
                        <el-radio value="Ip">IP addresses and CIDR ranges</el-radio>
                    </el-radio-group>
                </el-form-item>
                <el-form-item label="Entries (one per line)" for="ao-entries">
                    <el-input id="ao-entries" v-model="entriesText" type="textarea" :rows="8" spellcheck="false" />
                </el-form-item>
                <div class="ao-buttons">
                    <el-button id="ao-submit" type="primary" native-type="submit" :loading="busy">Save</el-button>
                    <el-button @click="editorVisible = false">Cancel</el-button>
                </div>
            </el-form>
        </el-dialog>
    </component>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox, ElNotification } from "element-plus";
    import AdminAclObjectsController, { AclObjectGroup, AclObjectKind } from "@/ApiClient/AdminAclObjectsController";
    import { getErrorMessages } from "@/ApiClient/AccountController";

    /** Administrator dialog: object groups used by access rules (ADR-055). */
    export default defineComponent({
        name: "AclObjects",
        props: {
            modelValue: { type: Boolean, default: false },
            /** Shown as a tab page instead of a dialog. */
            embedded: { type: Boolean, default: false },
        },
        emits: ["update:modelValue"],
        data() {
            return {
                groups: [] as AclObjectGroup[],
                loading: false,
                busy: false,
                errors: [] as string[],
                dialogErrors: [] as string[],
                editorVisible: false,
                editing: null as AclObjectGroup | null,
                form: { name: "", description: "", kind: "Email" as AclObjectKind },
                entriesText: "",
            };
        },
        computed: {
            rootProps(): Record<string, unknown> {
                return this.embedded
                    ? { class: "groups-tab" }
                    : { modelValue: this.modelValue, title: "Object groups", width: "760px", appendToBody: true, destroyOnClose: true };
            },
        },
        async mounted() {
            if (this.embedded) {
                await this.refresh();
            }
        },
        methods: {
            api() {
                return new AdminAclObjectsController();
            },
            async refresh() {
                this.loading = true;
                try {
                    this.groups = await this.api().list();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not load the object groups.");
                } finally {
                    this.loading = false;
                }
            },
            async openEditor(group: AclObjectGroup | null) {
                this.dialogErrors = [];
                this.editing = group;
                this.form = { name: "", description: "", kind: "Email" };
                this.entriesText = "";
                if (group) {
                    try {
                        const full = await this.api().get(group.id);
                        this.form = { name: full.name, description: full.description ?? "", kind: full.kind };
                        this.entriesText = full.entries.join("\n");
                    } catch (e: any) {
                        this.errors = getErrorMessages(e, "Could not load the group.");
                        return;
                    }
                }
                this.editorVisible = true;
            },
            async save() {
                this.busy = true;
                this.dialogErrors = [];
                try {
                    const entries = this.entriesText.split(/\r?\n|,|;/).map(v => v.trim()).filter(v => v);
                    if (this.editing) {
                        await this.api().update(this.editing.id, { name: this.form.name, description: this.form.description || null, entries });
                    } else {
                        await this.api().create({ name: this.form.name, description: this.form.description || null, kind: this.form.kind, entries });
                    }
                    this.editorVisible = false;
                    ElNotification.success({ title: "Saved", message: "Object group saved." });
                    await this.refresh();
                } catch (e: any) {
                    this.dialogErrors = getErrorMessages(e, "Could not save the group.");
                } finally {
                    this.busy = false;
                }
            },
            async remove(group: AclObjectGroup) {
                try {
                    await ElMessageBox.confirm(`Delete object group '$${group.name}'?`, "Delete object group",
                        { type: "warning", confirmButtonText: "Delete" });
                } catch {
                    return;
                }
                try {
                    await this.api().delete(group.id);
                    await this.refresh();
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not delete the group.");
                }
            },
        },
    });
</script>

<style scoped>
    .ao-hint {
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
    }

    .ao-toolbar {
        padding-bottom: 8px;
    }

    .ao-error {
        margin-bottom: 8px;
    }

    .ao-desc {
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
    }

    .ao-buttons {
        display: flex;
        gap: 6px;
    }
</style>
