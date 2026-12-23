<template>
    <component :is="embedded ? 'div' : 'el-dialog'" v-bind="rootProps" @update:model-value="$emit('update:modelValue', $event)" @open="refresh">
        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon :closable="false" class="ug-error" :title="e" />
        <div class="ug-toolbar">
            <el-button id="usergroups-new" type="primary" icon="Plus" @click="openEditor(null)">New group</el-button>
            <helplink article="user-groups" />
        </div>
        <el-table id="usergroups-table" :data="groups" v-loading="loading" stripe empty-text="No groups">
            <el-table-column label="Name" min-width="140">
                <template #default="scope">
                    <strong>{{ scope.row.name }}</strong>
                    <div class="ug-desc" v-if="scope.row.description">{{ scope.row.description }}</div>
                </template>
            </el-table-column>
            <el-table-column label="Members" width="90">
                <template #default="scope">{{ scope.row.members.length }}</template>
            </el-table-column>
            <el-table-column label="Permissions" min-width="170">
                <template #default="scope">
                    <el-tag v-if="scope.row.canMarkMessagesRead" size="small" class="ug-tag">Mark read</el-tag>
                    <el-tag v-if="scope.row.canDeleteMessages" size="small" class="ug-tag">Delete</el-tag>
                    <el-tag v-if="scope.row.canViewAllRecipients" size="small" class="ug-tag">All recipients</el-tag>
                    <span v-if="!scope.row.canMarkMessagesRead && !scope.row.canDeleteMessages && !scope.row.canViewAllRecipients">—</span>
                </template>
            </el-table-column>
            <el-table-column label="Status" width="90">
                <template #default="scope">
                    <el-tag :type="scope.row.isEnabled ? 'success' : 'info'" size="small">{{ scope.row.isEnabled ? "Enabled" : "Disabled" }}</el-tag>
                </template>
            </el-table-column>
            <el-table-column label="" width="260">
                <template #default="scope">
                    <el-button size="small" class="ug-edit" @click="openEditor(scope.row)">Edit</el-button>
                    <el-button size="small" class="ug-rules" @click="openRules(scope.row)">Access rules</el-button>
                    <el-button size="small" type="danger" class="ug-delete" @click="remove(scope.row)">Delete</el-button>
                </template>
            </el-table-column>
        </el-table>

        <access-expression v-model="rulesVisible" :group="rulesGroup" @saved="refresh" />

        <el-dialog v-model="editorVisible" :title="editing ? `Edit group ${editing.name}` : 'New group'" width="520px" append-to-body destroy-on-close>
            <el-alert v-for="(e, i) in dialogErrors" :key="i" type="error" show-icon :closable="false" class="ug-error" :title="e" />
            <el-form label-position="top" @submit.prevent="save">
                <el-form-item label="Name" for="ug-name">
                    <el-input id="ug-name" v-model="form.name" maxlength="100" autocomplete="off" />
                </el-form-item>
                <el-form-item label="Description" for="ug-description">
                    <el-input id="ug-description" v-model="form.description" maxlength="500" autocomplete="off" />
                </el-form-item>
                <el-form-item label="Permissions granted to members">
                    <el-checkbox id="ug-canread" v-model="form.canMarkMessagesRead">Can mark messages as read</el-checkbox>
                    <el-checkbox id="ug-candelete" v-model="form.canDeleteMessages">Can delete messages</el-checkbox>
                    <el-checkbox id="ug-canviewall" v-model="form.canViewAllRecipients">Can see all recipients (incl. BCC)</el-checkbox>
                </el-form-item>
                <el-form-item label="Members" for="ug-members">
                    <el-select id="ug-members" v-model="form.memberIds" multiple filterable placeholder="Select users" style="width: 100%">
                        <el-option v-for="u in userOptions" :key="u.id" :label="u.userName" :value="u.id" />
                    </el-select>
                </el-form-item>
                <el-form-item>
                    <el-checkbox id="ug-enabled" v-model="form.isEnabled">Enabled (a disabled group grants nothing)</el-checkbox>
                </el-form-item>
                <div class="ug-buttons">
                    <el-button id="ug-submit" type="primary" native-type="submit" :loading="busy">Save</el-button>
                    <el-button @click="editorVisible = false">Cancel</el-button>
                </div>
            </el-form>
        </el-dialog>
    </component>
</template>

<script lang="ts">
    import { defineComponent, PropType } from "vue";
    import { ElMessageBox, ElNotification } from "element-plus";
    import AdminUserGroupsController, { UserGroup } from "@/ApiClient/AdminUserGroupsController";
    import AdminUsersController, { AdminUser } from "@/ApiClient/AdminUsersController";
    import { getErrorMessages } from "@/ApiClient/AccountController";
    import AccessExpression from "@/components/accessexpression.vue";

    function emptyForm() {
        return {
            name: "",
            description: "",
            isEnabled: true,
            canMarkMessagesRead: false,
            canDeleteMessages: false,
            canViewAllRecipients: false,
            memberIds: [] as string[],
        };
    }

    /** Administrator dialog: user groups with permissions and members (ADR-053). */
    export default defineComponent({
        name: "UserGroups",
        components: { AccessExpression },
        props: {
            modelValue: { type: Boolean, default: false },
            /** Shown as a tab page instead of a dialog. */
            embedded: { type: Boolean, default: false },
            users: { type: Array as PropType<AdminUser[]>, default: () => [] },
        },
        emits: ["update:modelValue", "saved"],
        data() {
            return {
                groups: [] as UserGroup[],
                loading: false,
                busy: false,
                errors: [] as string[],
                dialogErrors: [] as string[],
                loadedUsers: [] as AdminUser[],
                rulesVisible: false,
                rulesGroup: null as UserGroup | null,
                editorVisible: false,
                editing: null as UserGroup | null,
                form: emptyForm(),
            };
        },
        computed: {
            userOptions(): AdminUser[] {
                return this.users.length > 0 ? this.users : this.loadedUsers;
            },
            rootProps(): Record<string, unknown> {
                return this.embedded
                    ? { class: "groups-tab" }
                    : { modelValue: this.modelValue, title: "User groups", width: "760px", appendToBody: true, destroyOnClose: true };
            },
        },
        async mounted() {
            if (this.embedded) {
                if (this.users.length === 0) {
                    try {
                        this.loadedUsers = await new AdminUsersController().list();
                    } catch {
                        this.loadedUsers = [];
                    }
                }
                await this.refresh();
            }
        },
        methods: {
            api() {
                return new AdminUserGroupsController();
            },
            async refresh() {
                this.loading = true;
                try {
                    this.groups = await this.api().list();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not load the user groups.");
                } finally {
                    this.loading = false;
                }
            },
            openRules(group: UserGroup) {
                this.rulesGroup = group;
                this.rulesVisible = true;
            },
            openEditor(group: UserGroup | null) {
                this.editing = group;
                this.dialogErrors = [];
                this.form = emptyForm();
                if (group) {
                    this.form.name = group.name;
                    this.form.description = group.description ?? "";
                    this.form.isEnabled = group.isEnabled;
                    this.form.canMarkMessagesRead = group.canMarkMessagesRead;
                    this.form.canDeleteMessages = group.canDeleteMessages;
                    this.form.canViewAllRecipients = group.canViewAllRecipients;
                    this.form.memberIds = group.members.map(m => m.userId);
                }
                this.editorVisible = true;
            },
            async save() {
                this.busy = true;
                this.dialogErrors = [];
                try {
                    const request = { ...this.form, description: this.form.description || null };
                    if (this.editing) {
                        await this.api().update(this.editing.id, request);
                    } else {
                        await this.api().create(request);
                    }
                    this.editorVisible = false;
                    ElNotification.success({ title: "Saved", message: "Group saved." });
                    await this.refresh();
                    this.$emit("saved");
                } catch (e: any) {
                    this.dialogErrors = getErrorMessages(e, "Could not save the group.");
                } finally {
                    this.busy = false;
                }
            },
            async remove(group: UserGroup) {
                try {
                    await ElMessageBox.confirm(`Delete group '${group.name}'? Its members lose the permissions it granted.`, "Delete group",
                        { type: "warning", confirmButtonText: "Delete" });
                } catch {
                    return;
                }
                try {
                    await this.api().delete(group.id);
                    await this.refresh();
                    this.$emit("saved");
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not delete the group.");
                }
            },
        },
    });
</script>

<style scoped>
    .ug-toolbar {
        padding-bottom: 8px;
    }

    .ug-error {
        margin-bottom: 8px;
    }

    .ug-desc {
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
    }

    .ug-tag {
        margin-right: 4px;
    }

    .ug-buttons {
        display: flex;
        gap: 6px;
    }
</style>
