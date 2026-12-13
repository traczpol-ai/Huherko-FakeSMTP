<template>
    <div class="apitokenadmin" id="apitokenadmin">
        <el-alert v-for="(e, i) in errors" :key="'e' + i" type="error" show-icon :title="e" class="apitokenadmin-alert" @close="errors = []" />
        <el-alert type="info" :closable="false" show-icon class="apitokenadmin-alert"
                  title="Tokens are shown here without their value: only the first and last three characters are kept as a hint, the token itself is stored only as a hash. Changing the length or lifetime affects new tokens only; existing tokens keep working until they expire or are revoked." />

        <h4>Length and lifetime of new tokens</h4>
        <el-form label-width="260px" size="small" @submit.prevent="save" class="apitokenadmin-form">
            <el-form-item label="Token length (characters)">
                <el-input-number id="apitokenadmin-length" v-model="form.tokenLength" :min="settings.minTokenLength" :max="settings.maxTokenLength" />
            </el-form-item>
            <el-form-item label="Maximum lifetime (days)">
                <el-input-number id="apitokenadmin-max" v-model="form.maxExpiryDays" :min="1" :max="settings.hardMaxExpiryDays" />
            </el-form-item>
            <el-form-item label="Default lifetime (days)">
                <el-input-number id="apitokenadmin-default" v-model="form.defaultExpiryDays" :min="1" :max="form.maxExpiryDays" />
            </el-form-item>
            <el-form-item>
                <el-button id="apitokenadmin-save" type="primary" native-type="submit" :loading="busy">Save</el-button>
                <el-button id="apitokenadmin-defaults" @click="form = { tokenLength: settings.minTokenLength, defaultExpiryDays: 90, maxExpiryDays: settings.hardMaxExpiryDays }">Restore defaults</el-button>
                <span class="apitokenadmin-limits">Length {{ settings.minTokenLength }}–{{ settings.maxTokenLength }}; lifetime at most {{ settings.hardMaxExpiryDays }} days (one year).</span>
            </el-form-item>
        </el-form>

        <h4>All API tokens</h4>
        <el-table :data="tokens" size="small" v-loading="loading" id="apitokenadmin-table" empty-text="No tokens have been created.">
            <el-table-column prop="userName" label="Owner" min-width="120" />
            <el-table-column prop="name" label="Name" min-width="130" />
            <el-table-column label="Token (first 3 … last 3)" min-width="150">
                <template #default="scope"><code>{{ scope.row.hint ?? scope.row.display }}</code></template>
            </el-table-column>
            <el-table-column label="Status" width="90">
                <template #default="scope">
                    <span :class="['apitokenadmin-status', 'apitokenadmin-status-' + scope.row.status]">{{ scope.row.status }}</span>
                </template>
            </el-table-column>
            <el-table-column label="Created" width="160"><template #default="scope">{{ formatDate(scope.row.createdAt) }}</template></el-table-column>
            <el-table-column label="Expires" width="160"><template #default="scope">{{ formatDate(scope.row.expiresAt) }}</template></el-table-column>
            <el-table-column label="Last used" width="160"><template #default="scope">{{ formatDate(scope.row.lastUsedAt) }}</template></el-table-column>
            <el-table-column width="190">
                <template #default="scope">
                    <el-button v-if="scope.row.status === 'active'" size="small" type="danger" class="apitokenadmin-revoke"
                               @click="revoke(scope.row)">Revoke</el-button>
                    <el-button v-if="activeCount(scope.row.userId) > 0" size="small" class="apitokenadmin-reset"
                               @click="resetUser(scope.row)">Reset all of user</el-button>
                </template>
            </el-table-column>
        </el-table>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox, ElMessage } from "element-plus";
    import { AdminApiTokensController, AdminApiToken, ApiTokenSettings } from "@/ApiClient/ApiTokensController";
    import { getErrorMessages } from "@/ApiClient/AccountController";

    /** Administrator view of all API tokens and the length/lifetime settings (ADR-076). */
    export default defineComponent({
        name: "ApiTokenAdmin",
        data() {
            return {
                api: new AdminApiTokensController(),
                tokens: [] as AdminApiToken[],
                settings: { tokenLength: 64, defaultExpiryDays: 90, maxExpiryDays: 365, minTokenLength: 64, maxTokenLength: 128, hardMaxExpiryDays: 365 } as ApiTokenSettings,
                form: { tokenLength: 64, defaultExpiryDays: 90, maxExpiryDays: 365 },
                loading: false,
                busy: false,
                errors: [] as string[],
            };
        },
        async mounted() {
            await this.load();
        },
        methods: {
            formatDate(value: string | null): string {
                return value ? new Date(value).toLocaleString() : "—";
            },
            async load() {
                this.loading = true;
                try {
                    this.settings = await this.api.getSettings();
                    this.form = { tokenLength: this.settings.tokenLength, defaultExpiryDays: this.settings.defaultExpiryDays, maxExpiryDays: this.settings.maxExpiryDays };
                    this.tokens = await this.api.listAll();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not load API tokens.");
                } finally {
                    this.loading = false;
                }
            },
            async save() {
                this.busy = true;
                try {
                    this.settings = await this.api.putSettings(this.form);
                    this.errors = [];
                    ElMessage.success("Saved. New tokens will use these settings.");
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not save the settings.");
                } finally {
                    this.busy = false;
                }
            },
            activeCount(userId: string): number {
                return this.tokens.filter(t => t.userId === userId && t.status === "active").length;
            },
            async resetUser(token: AdminApiToken) {
                try {
                    await ElMessageBox.confirm(`Revoke all ${this.activeCount(token.userId)} active tokens of ${token.userName}? Their scripts will stop working; the user can create new tokens.`, "Reset tokens",
                        { type: "warning", confirmButtonText: "Revoke all" });
                } catch {
                    return;
                }
                try {
                    await this.api.revokeAll(token.userId);
                    this.tokens = await this.api.listAll();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not reset the tokens.");
                }
            },
            async revoke(token: AdminApiToken) {
                try {
                    await ElMessageBox.confirm(`Revoke token "${token.name}" of ${token.userName}? Scripts that use it will stop working.`, "Revoke token",
                        { type: "warning", confirmButtonText: "Revoke" });
                } catch {
                    return;
                }
                try {
                    await this.api.revoke(token.userId, token.id);
                    this.tokens = await this.api.listAll();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not revoke the token.");
                }
            },
        },
    });
</script>

<style scoped>
    .apitokenadmin-alert { margin-bottom: 12px; }
    .apitokenadmin-limits { margin-left: 12px; color: var(--el-text-color-secondary); }
    .apitokenadmin-status { font-weight: 600; }
    .apitokenadmin-status-active { color: var(--el-color-success); }
    .apitokenadmin-status-expired, .apitokenadmin-status-revoked { color: var(--el-text-color-secondary); }
</style>
