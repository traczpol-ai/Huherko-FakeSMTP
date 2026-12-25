<template>
    <div class="entra vfillpanel">
        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon :title="e" class="entra-alert" @close="errors = []" />
        <el-alert v-if="message" type="success" show-icon :title="message" class="entra-alert" @close="message = ''" />

        <div class="entra-body" v-loading="loading">
            <h4>Microsoft Entra ID sign-in</h4>
            <el-alert type="info" :closable="false" show-icon class="entra-alert"
                      title="Entra ID only authenticates. Accounts are never created automatically and Entra groups grant no permissions; roles, local groups and access rules stay in this application. You can add several Entra ID tenants: each enabled tenant gets its own sign-in button, and every account is linked to exactly one tenant." />

            <el-form v-if="settings" label-width="180px" class="entra-form" @submit.prevent>
                <el-form-item label="Password sign-in">
                    <el-switch id="entra-local" v-model="settings.localLoginEnabled" @change="saveSettings" />
                    <span class="entra-hint">For ordinary users. Administrators can always sign in with a password (emergency access).</span>
                </el-form-item>
            </el-form>

            <h4>Tenants</h4>
            <el-alert v-if="tenantsWithoutRedirect.length" id="entra-redirect-missing" type="warning" :closable="false" show-icon class="entra-alert"
                      :title="`Enter the Redirect URI for: ${tenantsWithoutRedirect.join(', ')}`"
                      :description="`Press Edit and enter the address registered in Azure, for example ${callbackAddress}. Without it, sign-in uses the address from each request.`" />
            <el-table :data="tenants" size="small" id="entra-tenants" empty-text="No Entra ID tenant is configured yet.">
                <el-table-column prop="name" label="Name" />
                <el-table-column prop="tenantId" label="Tenant ID" min-width="150" />
                <el-table-column prop="clientId" label="Client ID" min-width="150" />
                <el-table-column label="Enabled" width="80"><template #default="{ row }">{{ row.isEnabled ? "yes" : "no" }}</template></el-table-column>
                <el-table-column label="Secret" width="110"><template #default="{ row }">{{ row.clientSecretConfigured ? "configured" : "none (PKCE)" }}</template></el-table-column>
                <el-table-column prop="linkedAccounts" label="Accounts" width="80" />
                <el-table-column width="260">
                    <template #default="{ row }">
                        <el-button size="small" class="entra-tenant-edit" @click="openTenant(row)">Edit</el-button>
                        <el-button size="small" class="entra-tenant-test" @click="test(row)">Test discovery</el-button>
                        <el-button size="small" type="danger" class="entra-tenant-delete" @click="removeTenant(row)">Delete</el-button>
                    </template>
                </el-table-column>
            </el-table>
            <el-button id="entra-setup-open" type="primary" class="entra-add" @click="setupDialog = true">Integrate with Entra ID</el-button>
            <el-button id="entra-tenant-add" class="entra-add" @click="openTenant(null)">Add tenant manually</el-button>
            <p class="entra-hint-block">
                Client secrets are never stored in the database. Set them in the server configuration as
                <code>Entra__Tenants__0__TenantId</code> and <code>Entra__Tenants__0__ClientSecret</code> (index 0, 1, 2, ...;
                matched by Tenant ID). The old <code>Entra__ClientSecret</code> still applies to the first tenant.
            </p>

            <h4>Linked accounts</h4>
            <el-table :data="links" size="small" id="entra-links" empty-text="No account is linked to Entra ID yet.">
                <el-table-column prop="userName" label="User" />
                <el-table-column label="Tenant"><template #default="{ row }">{{ row.tenantName || row.tenantId }}</template></el-table-column>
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
                <el-form-item label="Tenant">
                    <el-select id="entra-link-tenant" v-model="linkTenant" placeholder="Choose a tenant">
                        <el-option v-for="t in tenants" :key="t.tenantId" :label="t.name" :value="t.tenantId" />
                    </el-select>
                </el-form-item>
                <el-form-item label="UPN / e-mail"><el-input id="entra-link-upn" v-model="linkUpn" placeholder="user@contoso.com" /></el-form-item>
                <el-form-item label="Object ID (optional)"><el-input id="entra-link-oid" v-model="linkOid" placeholder="Entra object ID (GUID)" /></el-form-item>
                <el-form-item><el-button id="entra-link-save" type="primary" :disabled="!linkUser || !linkTenant || (!linkUpn && !linkOid)" @click="link">Link account</el-button></el-form-item>
            </el-form>
        </div>

        <entra-setup v-model="setupDialog" @done="refresh" />

        <el-dialog v-model="tenantDialog" :title="editingId ? 'Edit tenant' : 'Add tenant'" width="560px" append-to-body destroy-on-close>
            <el-alert v-for="(e, i) in dialogErrors" :key="i" type="error" :closable="false" show-icon class="entra-alert" :title="e" />
            <el-form label-width="140px" @submit.prevent>
                <el-form-item label="Name"><el-input id="entra-name" v-model="form.name" placeholder="Shown on the sign-in button, e.g. Contoso" /></el-form-item>
                <el-form-item label="Enabled"><el-switch id="entra-enabled" v-model="form.isEnabled" /></el-form-item>
                <el-form-item label="Tenant ID"><el-input id="entra-tenant" v-model="form.tenantId" placeholder="Directory (tenant) GUID" /></el-form-item>
                <el-form-item label="Client ID"><el-input id="entra-client" v-model="form.clientId" placeholder="Application (client) GUID" /></el-form-item>
                <el-form-item label="Scopes"><el-input id="entra-scopes" v-model="form.scopes" placeholder="openid profile email" /></el-form-item>
                <el-form-item label="Redirect URI">
                    <el-input id="entra-redirect" v-model="form.redirectUri" :placeholder="callbackAddress" />
                    <span class="entra-hint">Enter exactly the address registered in Azure.</span>
                </el-form-item>
            </el-form>
            <template #footer>
                <el-button @click="tenantDialog = false">Cancel</el-button>
                <el-button id="entra-save" type="primary" :loading="saving" @click="saveTenant">Save</el-button>
            </template>
        </el-dialog>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox } from "element-plus";
    import EntraController, { EntraLink, EntraSettings, EntraTenant } from "@/ApiClient/EntraController";
    import { getErrorMessages } from "@/ApiClient/AccountController";
    import EntraSetup from "@/components/entrasetup.vue";
    import axios from "axios";

    function emptyTenantForm() {
        return { name: "", tenantId: "", clientId: "", scopes: "openid profile email", redirectUri: "", isEnabled: true };
    }

    export default defineComponent({
        name: "EntraSettings",
        components: { EntraSetup },
        data() {
            return {
                api: new EntraController(),
                settings: null as EntraSettings | null,
                tenants: [] as EntraTenant[],
                links: [] as EntraLink[],
                users: [] as { id: string; userName: string }[],
                loading: false,
                saving: false,
                errors: [] as string[],
                dialogErrors: [] as string[],
                message: "",
                tenantDialog: false,
                setupDialog: false,
                editingId: "" as string,
                form: emptyTenantForm(),
                linkUser: "",
                linkTenant: "",
                linkUpn: "",
                linkOid: "",
            };
        },
        computed: {
            tenantsWithoutRedirect(): string[] {
                return this.tenants.filter(t => !t.redirectUri).map(t => t.name);
            },
            /** The callback under the address of this page; Azure accepts only https, or http on localhost. */
            callbackAddress(): string {
                const { protocol, hostname, origin, pathname } = window.location;
                const base = protocol === "https:" || hostname === "localhost" ? origin + pathname.replace(/[^/]*$/, "") : "https://<this server>/";
                return base + (this.settings?.callbackPath ?? "").replace(/^\//, "");
            },
        },
        async mounted() {
            await this.refresh();
        },
        methods: {
            async refresh() {
                this.loading = true;
                try {
                    this.settings = await this.api.getSettings();
                    this.tenants = await this.api.tenants();
                    this.links = await this.api.links();
                    this.users = (await axios.get(`api/admin/users`)).data;
                    if (!this.linkTenant && this.tenants.length === 1) {
                        this.linkTenant = this.tenants[0].tenantId;
                    }
                } catch (e) {
                    this.errors = getErrorMessages(e, "Could not load Entra ID settings.");
                } finally {
                    this.loading = false;
                }
            },
            async saveSettings() {
                this.errors = [];
                try {
                    this.settings = await this.api.putSettings(this.settings!.localLoginEnabled);
                    this.message = "Saved.";
                } catch (e) {
                    this.errors = getErrorMessages(e, "Saving failed.");
                    this.settings = await this.api.getSettings();
                }
            },
            openTenant(t: EntraTenant | null) {
                this.dialogErrors = [];
                this.editingId = t ? t.id : "";
                this.form = t
                    ? { name: t.name, tenantId: t.tenantId, clientId: t.clientId, scopes: t.scopes, redirectUri: t.redirectUri ?? "", isEnabled: t.isEnabled }
                    : emptyTenantForm();
                this.tenantDialog = true;
            },
            async saveTenant() {
                this.saving = true;
                this.dialogErrors = [];
                const body = { ...this.form, redirectUri: this.form.redirectUri || null };
                try {
                    if (this.editingId) {
                        await this.api.updateTenant(this.editingId, body);
                    } else {
                        await this.api.createTenant(body);
                    }
                    this.tenantDialog = false;
                    this.message = "Saved.";
                    await this.refresh();
                } catch (e) {
                    this.dialogErrors = getErrorMessages(e, "Saving failed.");
                } finally {
                    this.saving = false;
                }
            },
            async removeTenant(t: EntraTenant) {
                this.errors = [];
                try {
                    await ElMessageBox.confirm(`Delete the tenant "${t.name}"? Its sign-in button disappears.`, "Delete tenant", { type: "warning" });
                } catch {
                    return;
                }
                try {
                    await this.api.deleteTenant(t.id);
                    this.message = "Tenant deleted.";
                    await this.refresh();
                } catch (e) {
                    this.errors = getErrorMessages(e, "Deleting failed.");
                }
            },
            async test(t: EntraTenant) {
                this.errors = [];
                try {
                    const r = await this.api.test(t.id);
                    if (r.succeeded) { this.message = `${t.name}: ${r.message}`; } else { this.errors = [`${t.name}: ${r.message}`]; }
                } catch (e) {
                    this.errors = getErrorMessages(e, "Test failed.");
                }
            },
            async link() {
                this.errors = [];
                try {
                    await this.api.putLink(this.linkUser, this.linkTenant || null, this.linkUpn || null, this.linkOid || null);
                    this.linkUser = this.linkUpn = this.linkOid = "";
                    this.links = await this.api.links();
                    this.tenants = await this.api.tenants();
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
                    this.tenants = await this.api.tenants();
                } catch (e) {
                    this.errors = getErrorMessages(e, "Unlinking failed.");
                }
            },
        },
    });
</script>

<style scoped>
    /* One column: in a row the body took the width of its table and the messages were cut off on the right. */
    .entra { padding: 8px 12px; overflow: auto; flex-direction: column; justify-content: flex-start; }
    .entra-body { flex: none; min-width: 0; }
    .entra-form { max-width: 720px; margin: 8px 0 16px; }
    .entra-alert { margin-bottom: 8px; }
    .entra-add { margin: 8px 8px 8px 0; }
    .entra-hint { margin-left: 12px; color: var(--el-text-color-secondary); font-size: 0.85em; }
    .entra-hint-block { color: var(--el-text-color-secondary); font-size: 0.85em; max-width: 720px; }
</style>
