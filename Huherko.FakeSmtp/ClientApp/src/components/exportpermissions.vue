<template>
    <div class="exportperm vfillpanel">
        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon :title="e" class="exportperm-alert" @close="errors = []" />
        <el-alert type="info" :closable="false" show-icon class="exportperm-alert"
                  title="Permissions add up: an account has a format when it, or any enabled group it belongs to, grants it. Administrators have every format; exporting another user's mailbox always needs EXPORT_OTHER_USERS." />
        <div v-loading="loading">
            <h4>Users</h4>
            <el-table :data="list?.users ?? []" size="small" id="exportperm-users">
                <el-table-column prop="name" label="User" width="200" />
                <el-table-column label="Permissions">
                    <template #default="{ row }">
                        <el-checkbox-group v-model="row.permissions" @change="saveUser(row)">
                            <el-checkbox v-for="p in list!.allPermissions" :key="p" :value="p" :label="p.replace('EXPORT_', '')" />
                        </el-checkbox-group>
                    </template>
                </el-table-column>
            </el-table>
            <h4>User groups</h4>
            <el-table :data="list?.groups ?? []" size="small" id="exportperm-groups" empty-text="No user groups.">
                <el-table-column prop="name" label="Group" width="200" />
                <el-table-column label="Permissions">
                    <template #default="{ row }">
                        <el-checkbox-group v-model="row.permissions" @change="saveGroup(row)">
                            <el-checkbox v-for="p in list!.allPermissions" :key="p" :value="p" :label="p.replace('EXPORT_', '')" />
                        </el-checkbox-group>
                    </template>
                </el-table-column>
            </el-table>
        </div>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import ExportsController, { ExportPermissionsList, ExportPermissionSubject } from "@/ApiClient/ExportsController";
    import { getErrorMessages } from "@/ApiClient/AccountController";

    export default defineComponent({
        name: "ExportPermissions",
        data() {
            return { api: new ExportsController(), list: null as ExportPermissionsList | null, loading: false, errors: [] as string[] };
        },
        async mounted() {
            this.loading = true;
            try { this.list = await this.api.permissions(); } catch (e) { this.errors = getErrorMessages(e, "Could not load export permissions."); } finally { this.loading = false; }
        },
        methods: {
            async saveUser(row: ExportPermissionSubject) {
                this.errors = [];
                try { await this.api.setUserPermissions(row.id, row.permissions); } catch (e) { this.errors = getErrorMessages(e, "Saving failed."); }
            },
            async saveGroup(row: ExportPermissionSubject) {
                this.errors = [];
                try { await this.api.setGroupPermissions(row.id, row.permissions); } catch (e) { this.errors = getErrorMessages(e, "Saving failed."); }
            },
        },
    });
</script>

<style scoped>
    .exportperm { padding: 8px 12px; overflow: auto; }
    .exportperm-alert { margin-bottom: 8px; }
</style>
