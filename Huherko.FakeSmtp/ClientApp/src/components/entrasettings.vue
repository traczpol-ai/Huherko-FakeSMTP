<template>
    <div class="entra vfillpanel">
        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon :title="e" class="entra-alert" @close="errors = []" />
        <el-alert v-if="message" type="success" show-icon :title="message" class="entra-alert" @close="message = ''" />

        <div class="entra-body" v-loading="loading">
            <h4>Microsoft Entra ID sign-in</h4>
            <el-alert type="info" :closable="false" show-icon class="entra-alert"
                      title="Entra ID only authenticates. Accounts are never created automatically and Entra groups grant no permissions; roles, local groups and access rules stay in this application." />
            <el-form v-if="settings" label-width="180px" class="entra-form" @submit.prevent>
                <el-form-item label="Enabled"><el-switch id="entra-enabled" v-model="settings.isEnabled" /></el-form-item>
                <el-form-item label="Tenant ID"><el-input id="entra-tenant" v-model="settings.tenantId" placeholder="Directory (tenant) GUID" /></el-form-item>
                <el-form-item label="Client ID"><el-input id="entra-client" v-model="settings.clientId" placeholder="Application (client) GUID" /></el-form-item>
                <el-form-item label="Scopes"><el-input id="entra-scopes" v-model="settings.scopes" placeholder="openid profile email" /></el-form-item>
                <el-form-item label="Redirect URI">
                    <el-input id="entra-redirect" v-model="settings.redirectUri" :placeholder="`https://<this server>/${settings.callbackPath}`" />
                </el-form-item>
                <el-form-item label="Password sign-in">
                    <el-switch id="entra-local" v-model="settings.localLoginEnabled" />
                    <span class="entra-hint">Administrators can always sign in with a password (emergency access).</span>
                </el-form-item>
                <el-form-item label="Client secret">
                    <span id="entra-secret-state">{{ settings.clientSecretConfigured ? "configured on the server" : "not configured (public client with PKCE)" }}</span>
                    <span class="entra-hint">Set with the Entra__ClientSecret environment variable; it is never shown or stored in the database.</span>
                </el-form-item>
                <el-form-item>
                    <el-button id="entra-save" type="primary" :loading="saving" @click="save">Save</el-button>
                    <el-button id="entra-test" :loading="testing" @click="test">Test discovery</el-button>
                </el-form-item>
            </el-form>

            <h4>Linked accounts</h4>
            <el-table :data="links" size="small" id="entra-links" empty-text="No account is linked to Entra ID yet.">
                <el-table-column prop="userName" label="User" />
                <el-table-column prop="expectedUpn" label="Expected UPN / e-mail" />
                <el-table-column label="Object ID"><template #default="{ row }">{{ row.objectId || "waiting for first sign-in" }}</template></el-table-column>
                <el-table-column label="Last sign-in"><template #default="{ row }">{{ row.lastLoginAt ? new Date(row.lastLoginAt).toLocaleString() : "—" }}</template></el-table-column>
                <el-table-column width="100"><template #default="{ row }"><el-button size="small" @click="unlink(row.userId)">Unlink</el-button></template></el-table-column>
            </el-table>

            <el-form label-width="180px" class="entra-form" @submit.prevent>
                <el-form-item label="Local user">
                    <el-select id="entra-link-user" v-model="linkUser" filterable placeholder="Choose a user">
                        <el-option v-for="u in users" :key="u.id" :label="u.userName" :value="u.id" />
                    </el-select>
                </el-form-item>
                <el-form-item label="UPN / e-mail"><el-input id="entra-link-upn" v-model="linkUpn" placeholder="user@contoso.com" /></el-form-item>
                <el-form-item label="Object ID (optional)"><el-input id="entra-link-oid" v-model="linkOid" placeholder="Entra object ID (GUID)" /></el-form-item>
                <el-form-item><el-button id="entra-link-save" type="primary" :disabled="!linkUser || (!linkUpn && !linkOid)" @click="link">Link account</el-button></el-form-item>
            </el-form>
        </div>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import EntraController, { EntraLink, EntraSettings } from "@/ApiClient/EntraController";
    import { getErrorMessages } from "@/ApiClient/AccountController";
    import axios from "axios";

    export default defineComponent({
        name: "EntraSettings",
        data() {
            return {
                api: new EntraController(),
                settings: null as EntraSettings | null,
                links: [] as EntraLink[],
                users: [] as { id: string; userName: string }[],
                loading: false,
                saving: false,
                testing: false,
                errors: [] as string[],
                message: "",
                linkUser: "",
                linkUpn: "",
                linkOid: "",
            };
        },
        async mounted() {
            await this.refresh();
        },
        methods: {
            async refresh() {
                this.loading = true;
                try {
                    this.settings = await this.api.getSettings();
                    this.links = await this.api.links();
                    this.users = (await axios.get(`api/admin/users`)).data;
                } catch (e) {
                    this.errors = getErrorMessages(e, "Could not load Entra ID settings.");
                } finally {
                    this.loading = false;
                }
            },
            async save() {
                this.saving = true;
                this.errors = [];
                try {
                    this.settings = await this.api.putSettings(this.settings!);
                    this.message = "Saved.";
                } catch (e) {
                    this.errors = getErrorMessages(e, "Saving failed.");
                } finally {
                    this.saving = false;
                }
            },
            async test() {
                this.testing = true;
                this.errors = [];
                try {
                    const r = await this.api.test();
                    if (r.succeeded) { this.message = r.message; } else { this.errors = [r.message]; }
                } catch (e) {
                    this.errors = getErrorMessages(e, "Test failed.");
                } finally {
                    this.testing = false;
                }
            },
            async link() {
                this.errors = [];
                try {
                    await this.api.putLink(this.linkUser, this.linkUpn || null, this.linkOid || null);
                    this.linkUser = this.linkUpn = this.linkOid = "";
                    this.links = await this.api.links();
                    this.message = "Account linked.";
                } catch (e) {
                    this.errors = getErrorMessages(e, "Linking failed.");
                }
            },
            async unlink(userId: string) {
                this.errors = [];
                try {
                    await this.api.deleteLink(userId);
                    this.links = await this.api.links();
                } catch (e) {
                    this.errors = getErrorMessages(e, "Unlinking failed.");
                }
            },
        },
    });
</script>

<style scoped>
    .entra { padding: 8px 12px; overflow: auto; }
    .entra-form { max-width: 720px; margin: 8px 0 16px; }
    .entra-alert { margin-bottom: 8px; }
    .entra-hint { margin-left: 12px; color: var(--el-text-color-secondary); font-size: 0.85em; }
</style>
