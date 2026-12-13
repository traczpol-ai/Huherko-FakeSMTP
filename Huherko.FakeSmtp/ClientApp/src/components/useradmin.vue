<template>
    <div class="useradmin vfillpanel">
        <div class="toolbar">
            <el-button id="useradmin-new" type="primary" icon="Plus" @click="openCreate">New user</el-button>
            <el-button icon="Refresh" title="Refresh" @click="refresh" :loading="loading"></el-button>
        </div>

        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon class="useradmin-error" :title="e" @close="errors = []" />

        <el-alert v-if="legacy && legacy.importable.length > 0" id="useradmin-legacy" type="warning" show-icon :closable="false" class="useradmin-error"
                  :title="`${legacy.importable.length} legacy SMTP user(s) from the settings file (ServerOptions.Users) are not accounts yet: ${legacy.importable.join(', ')}`">
            <p class="useradmin-hint">Their passwords are stored in plain text in the settings file. Import them as database accounts (role User, passwords hashed, default mailbox kept), then remove the entries from the settings file.</p>
            <el-button id="useradmin-legacy-import" size="small" type="warning" :loading="busy" @click="importLegacy">Import legacy SMTP users</el-button>
        </el-alert>

        <el-table id="useradmin-table" :data="users" v-loading="loading" stripe class="fill" empty-text="No users">
            <el-table-column prop="userName" label="Login" min-width="140" />
            <el-table-column prop="displayName" label="Display name" min-width="140" />
            <el-table-column prop="role" label="Role" width="130" />
            <el-table-column label="Status" min-width="200">
                <template #default="scope">
                    <el-tag v-if="scope.row.isEnabled" type="success" size="small">Enabled</el-tag>
                    <el-tag v-else type="info" size="small">Disabled</el-tag>
                    <el-tag v-if="scope.row.isLockedOut" type="danger" size="small">Locked out</el-tag>
                    <el-tag v-if="scope.row.mustChangePassword" type="warning" size="small">Must change password</el-tag>
                    <el-tag v-if="(scope.row.passkeyRequired || scope.row.passkeyRequiredGlobally) && scope.row.role !== 'Administrator' && scope.row.authMethod === 'Local'" type="success" size="small" class="useradmin-passkey-tag"
                            :title="scope.row.passkeyCount + ' passkey(s) registered'">Passkey required ({{ scope.row.passkeyCount }})</el-tag>
                </template>
            </el-table-column>
            <el-table-column label="Sign-in" min-width="150">
                <template #default="scope">
                    <el-tag v-if="scope.row.authMethod === 'Entra'" type="primary" size="small" class="useradmin-auth-entra"
                            :title="(scope.row.entraLinked ? 'Linked to an Entra ID object' : 'Waiting for first Entra sign-in with ' + scope.row.entraUpn) + ' (tenant ' + scope.row.entraTenantId + ')'">Entra ID{{ scope.row.entraLinked ? '' : ' (pending)' }}</el-tag>
                    <el-tag v-else type="info" size="small" class="useradmin-auth-local">Local password</el-tag>
                </template>
            </el-table-column>
            <el-table-column label="Permissions" min-width="180">
                <template #default="scope">
                    <span v-if="scope.row.role === 'Administrator'">All</span>
                    <template v-else>
                        <el-tag v-if="scope.row.canMarkMessagesRead" size="small">Mark read</el-tag>
                        <el-tag v-if="scope.row.canDeleteMessages" size="small">Delete</el-tag>
                        <el-tag v-if="scope.row.canViewAllRecipients" size="small" type="warning">All recipients</el-tag>
                        <span v-if="!scope.row.canMarkMessagesRead && !scope.row.canDeleteMessages && !scope.row.canViewAllRecipients">Read only</span>
                    </template>
                </template>
            </el-table-column>
            <el-table-column label="Access" min-width="150">
                <template #default="scope">
                    <span v-if="scope.row.role === 'Administrator'">All messages</span>
                    <el-tag v-else-if="scope.row.accessRuleCount === 0" type="info" size="small" class="useradmin-norules">No rules</el-tag>
                    <span v-else class="useradmin-rulecount">{{ scope.row.accessRuleCount }} {{ scope.row.accessRuleCount === 1 ? "rule" : "rules" }}</span>
                </template>
            </el-table-column>
            <el-table-column label="Last login" width="170">
                <template #default="scope">{{ formatDate(scope.row.lastLoginAt) }}</template>
            </el-table-column>
            <el-table-column label="" width="660">
                <template #default="scope">
                    <el-button size="small" @click="openEdit(scope.row)" class="useradmin-edit">Edit</el-button>
                    <el-button size="small" @click="openRules(scope.row)" class="useradmin-rules">Access rules</el-button>
                    <el-button size="small" @click="openTokens(scope.row)" class="useradmin-tokens">API tokens</el-button>
                    <el-button size="small" @click="openReset(scope.row)" :disabled="isSelf(scope.row)" class="useradmin-reset">Reset password</el-button>
                    <el-button size="small" v-if="scope.row.passkeyCount > 0" @click="resetPasskeys(scope.row)" class="useradmin-reset-passkeys">Reset passkeys</el-button>
                    <el-button size="small" v-if="scope.row.isLockedOut" @click="unlock(scope.row)">Unlock</el-button>
                    <el-button size="small" type="danger" @click="remove(scope.row)" :disabled="isSelf(scope.row)">Delete</el-button>
                </template>
            </el-table-column>
        </el-table>

        <user-access-rules v-model="rulesVisible" :user="rulesUser" @saved="refresh" />
        <api-tokens v-model="tokensVisible" :user-id="tokensUser?.id ?? null" :user-name="tokensUser?.userName ?? null" />

        <el-dialog v-model="dialogVisible" :title="dialogTitle" width="480px" append-to-body destroy-on-close>
            <el-alert v-for="(e, i) in dialogErrors" :key="i" type="error" :closable="false" show-icon class="useradmin-error useradmin-dialog-error" :title="e" />
            <el-form label-position="top" @submit.prevent="submitDialog">
                <template v-if="mode === 'create' || mode === 'edit'">
                    <el-form-item label="Login" for="ua-username">
                        <el-input id="ua-username" v-model="form.userName" autocomplete="off" />
                    </el-form-item>
                </template>
                <template v-if="mode === 'create'">
                    <el-form-item label="Authentication">
                        <el-radio-group id="ua-authmethod" v-model="form.authMethod">
                            <el-radio value="Local">Local (password)</el-radio>
                            <el-radio value="Entra">Microsoft Entra ID</el-radio>
                        </el-radio-group>
                    </el-form-item>
                    <el-form-item v-if="form.authMethod === 'Entra'" label="Entra ID tenant" for="ua-entratenant">
                        <el-select id="ua-entratenant" v-model="form.entraTenantId" placeholder="Choose the tenant of this account">
                            <el-option v-for="t in entraTenants" :key="t.tenantId" :label="t.name + (t.isEnabled ? '' : ' (disabled)')" :value="t.tenantId" />
                        </el-select>
                    </el-form-item>
                    <el-form-item v-if="form.authMethod === 'Entra'" label="Entra e-mail / UPN (optional, defaults to the login)" for="ua-entraupn">
                        <el-input id="ua-entraupn" v-model="form.entraUpn" autocomplete="off" placeholder="user@contoso.example" />
                    </el-form-item>
                </template>
                <template v-if="mode !== 'reset'">
                    <el-form-item label="Display name" for="ua-displayname">
                        <el-input id="ua-displayname" v-model="form.displayName" autocomplete="off" />
                    </el-form-item>
                    <el-form-item label="Role">
                        <el-radio-group id="ua-role" v-model="form.role" :disabled="mode === 'edit' && isSelf(editing)">
                            <el-radio value="User">User</el-radio>
                            <el-radio value="Administrator">Administrator</el-radio>
                        </el-radio-group>
                    </el-form-item>
                    <el-form-item label="Default mailbox (SMTP)" for="ua-defaultmailbox">
                        <el-select id="ua-defaultmailbox" v-model="form.defaultMailbox" style="width: 220px;">
                            <el-option v-for="name in mailboxNames" :key="name" :label="name" :value="name" />
                        </el-select>
                        <p class="useradmin-hint">Mail sent with this account's SMTP login goes to this mailbox when "Deliver messages to sending user's default mailbox" is on (Settings &gt; Mailboxes).</p>
                    </el-form-item>
                    <el-form-item label="Permissions (User role)">
                        <el-checkbox id="ua-canread" v-model="form.canMarkMessagesRead">Can mark messages as read</el-checkbox>
                        <el-checkbox id="ua-candelete" v-model="form.canDeleteMessages">Can delete messages</el-checkbox>
                        <el-checkbox id="ua-canviewallrecipients" v-model="form.canViewAllRecipients">Can see all recipients (incl. BCC)</el-checkbox>
                    </el-form-item>
                    <el-form-item v-if="mode === 'edit'" label="Account">
                        <el-checkbox id="ua-enabled" v-model="form.isEnabled" :disabled="isSelf(editing)">Enabled</el-checkbox>
                        <el-checkbox id="ua-mustchange" v-model="form.mustChangePassword" :disabled="isSelf(editing)">Must change password at next sign in</el-checkbox>
                    </el-form-item>
                    <el-form-item v-if="mode === 'edit' && editing && editing.authMethod === 'Local'" label="Multi-factor">
                        <el-checkbox id="ua-passkey" v-model="form.passkeyRequired" :disabled="form.role === 'Administrator'">Require a passkey (phishing-resistant MFA) at sign in</el-checkbox>
                        <p class="useradmin-hint" v-if="form.role === 'Administrator'">Does not apply to administrators; the built-in sign-in always works with the password.</p>
                        <p class="useradmin-hint" v-else-if="editing && editing.passkeyRequiredGlobally">A global passkey requirement is on (Settings, Passkeys), so this account needs a passkey regardless of this box.</p>
                        <p class="useradmin-hint" v-else>After the password the user confirms with a passkey (Windows Hello, Microsoft Authenticator, password manager, security key). A user without a passkey registers one at the next sign in. IMAP, POP3, SMTP and API tokens are not affected.</p>
                    </el-form-item>
                </template>
                <template v-if="mode === 'create' && form.authMethod === 'Entra'">
                    <p class="useradmin-hint" id="ua-entra-hint">No password is set. The account is linked to Entra ID automatically by e-mail/UPN the first time the person signs in with Microsoft; the account is matched only inside the tenant chosen above, which must be configured first.</p>
                </template>
                <template v-else-if="mode !== 'edit'">
                    <el-form-item :label="mode === 'create' ? 'Temporary password' : 'New temporary password'" for="ua-password">
                        <el-input id="ua-password" v-model="form.password" type="password" autocomplete="new-password" show-password />
                    </el-form-item>
                    <el-form-item label="Confirm password" for="ua-confirm">
                        <el-input id="ua-confirm" v-model="form.confirmPassword" type="password" autocomplete="new-password" show-password />
                    </el-form-item>
                    <p class="useradmin-hint">Użytkownik musi zmienić to hasło przy pierwszym logowaniu. Hasło nie jest nigdzie wyświetlane ani zapisywane w logach.</p>
                </template>
                <div class="useradmin-buttons">
                    <el-button id="ua-submit" type="primary" native-type="submit" :loading="busy">Save</el-button>
                    <el-button @click="dialogVisible = false">Cancel</el-button>
                </div>
            </el-form>
        </el-dialog>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox, ElNotification } from "element-plus";
    import AdminUsersController, { AdminUser, LegacyUsersStatus } from "@/ApiClient/AdminUsersController";
    import EntraController, { EntraTenant } from "@/ApiClient/EntraController";
    import { getErrorMessages } from "@/ApiClient/AccountController";
    import { getCachedAccount } from "@/AccountState";
    import UserAccessRules from "@/components/useraccessrules.vue";
    import ApiTokens from "@/components/apitokens.vue";
    import ServerController from "@/ApiClient/ServerController";

    type Mode = "create" | "edit" | "reset";

    function emptyForm() {
        return {
            userName: "",
            displayName: "" as string | null,
            role: "User",
            isEnabled: true,
            mustChangePassword: false,
            passkeyRequired: false,
            canMarkMessagesRead: false,
            canDeleteMessages: false,
            canViewAllRecipients: false,
            defaultMailbox: "Default",
            password: "",
            confirmPassword: "",
            authMethod: "Local" as "Local" | "Entra",
            entraUpn: "",
            entraTenantId: "",
        };
    }

    /** Panel administratora: użytkownicy, role i uprawnienia (etap 4), reguły dostępu (etap 10a). Widoczny tylko dla roli Administrator. */
    export default defineComponent({
        name: "UserAdmin",
        components: { UserAccessRules, ApiTokens },
        data() {
            return {
                users: [] as AdminUser[],
                loading: false,
                busy: false,
                errors: [] as string[],
                dialogErrors: [] as string[],
                dialogVisible: false,
                mode: "create" as Mode,
                editing: null as AdminUser | null,
                form: emptyForm(),
                rulesVisible: false,
                rulesUser: null as AdminUser | null,
                tokensVisible: false,
                tokensUser: null as AdminUser | null,
                entraTenants: [] as EntraTenant[],
                mailboxNames: ["Default"] as string[],
                legacy: null as LegacyUsersStatus | null,
            };
        },
        computed: {
            dialogTitle(): string {
                switch (this.mode) {
                    case "create": return "New user";
                    case "edit": return `Edit ${this.editing?.userName ?? ""}`;
                    default: return `Reset password: ${this.editing?.userName ?? ""}`;
                }
            },
        },
        async mounted() {
            await this.refresh();
        },
        methods: {
            api() {
                return new AdminUsersController();
            },
            isSelf(user: AdminUser | null): boolean {
                return !!user && user.userName.toLowerCase() === (getCachedAccount()?.userName ?? "").toLowerCase();
            },
            formatDate(value: string | null): string {
                return value ? new Date(value).toLocaleString() : "—";
            },
            async refresh() {
                this.loading = true;
                try {
                    this.users = await this.api().list();
                    this.errors = [];
                    try {
                        this.legacy = await this.api().legacyUsersStatus();
                    } catch {
                        this.legacy = null;
                    }
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Nie udało się pobrać listy użytkowników.");
                } finally {
                    this.loading = false;
                }
            },
            open(mode: Mode, user: AdminUser | null) {
                this.mode = mode;
                this.editing = user;
                this.dialogErrors = [];
                this.form = emptyForm();
                if (user) {
                    this.form.userName = user.userName;
                    this.form.displayName = user.displayName ?? "";
                    this.form.role = user.role;
                    this.form.isEnabled = user.isEnabled;
                    this.form.mustChangePassword = user.mustChangePassword;
                    this.form.passkeyRequired = user.passkeyRequired;
                    this.form.canMarkMessagesRead = user.canMarkMessagesRead;
                    this.form.canDeleteMessages = user.canDeleteMessages;
                    this.form.canViewAllRecipients = user.canViewAllRecipients;
                    this.form.defaultMailbox = user.defaultMailbox || "Default";
                }
                this.dialogVisible = true;
                this.loadMailboxNames(this.form.defaultMailbox);
            },
            async loadMailboxNames(current: string) {
                const names = ["Default"];
                try {
                    const server = await new ServerController().getServer();
                    for (const m of server.mailboxes ?? []) {
                        if (m.name && !names.includes(m.name)) names.push(m.name);
                    }
                } catch {
                    // bez listy skrzynek zostaje tylko Default i bieżąca wartość
                }
                if (current && !names.includes(current)) names.push(current);
                this.mailboxNames = names;
            },
            async importLegacy() {
                this.busy = true;
                try {
                    const result = await this.api().importLegacyUsers();
                    ElNotification.success({ title: "Imported", message: `Imported ${result.imported.length} account(s). Remove the entries from the settings file.` });
                    await this.refresh();
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not import the legacy users.");
                } finally {
                    this.busy = false;
                }
            },
            async openCreate() {
                this.open("create", null);
                try {
                    this.entraTenants = await new EntraController().tenants();
                    if (this.entraTenants.length === 1) {
                        this.form.entraTenantId = this.entraTenants[0].tenantId;
                    }
                } catch {
                    this.entraTenants = [];
                }
            },
            openEdit(user: AdminUser) { this.open("edit", user); },
            openReset(user: AdminUser) { this.open("reset", user); },
            openTokens(user: AdminUser) {
                this.tokensUser = user;
                this.tokensVisible = true;
            },
            openRules(user: AdminUser) {
                this.rulesUser = user;
                this.rulesVisible = true;
            },
            async submitDialog() {
                this.busy = true;
                this.dialogErrors = [];
                try {
                    if (this.mode === "create") {
                        await this.api().create({
                            userName: this.form.userName,
                            displayName: this.form.displayName || null,
                            role: this.form.role,
                            password: this.form.authMethod === "Entra" ? "" : this.form.password,
                            confirmPassword: this.form.authMethod === "Entra" ? "" : this.form.confirmPassword,
                            canMarkMessagesRead: this.form.canMarkMessagesRead,
                            canDeleteMessages: this.form.canDeleteMessages,
                            canViewAllRecipients: this.form.canViewAllRecipients,
                            defaultMailbox: this.form.defaultMailbox === "Default" ? "" : this.form.defaultMailbox,
                            authMethod: this.form.authMethod,
                            entraUpn: this.form.authMethod === "Entra" ? (this.form.entraUpn || null) : null,
                            entraTenantId: this.form.authMethod === "Entra" ? (this.form.entraTenantId || null) : null,
                        });
                    } else if (this.mode === "edit" && this.editing) {
                        await this.api().update(this.editing.id, {
                            userName: this.form.userName,
                            displayName: this.form.displayName ?? "",
                            role: this.form.role,
                            isEnabled: this.form.isEnabled,
                            mustChangePassword: this.form.mustChangePassword,
                            canMarkMessagesRead: this.form.canMarkMessagesRead,
                            canDeleteMessages: this.form.canDeleteMessages,
                            canViewAllRecipients: this.form.canViewAllRecipients,
                            defaultMailbox: this.form.defaultMailbox === "Default" ? "" : this.form.defaultMailbox,
                            // ADR-076: dla administratora serwer ignoruje flagę, więc jej nie wysyłamy.
                            passkeyRequired: this.editing.authMethod === "Local" && this.form.role !== "Administrator" ? this.form.passkeyRequired : undefined,
                        });
                    } else if (this.mode === "reset" && this.editing) {
                        await this.api().resetPassword(this.editing.id, this.form.password, this.form.confirmPassword);
                    }
                    // Hasła nie zostają w pamięci komponentu po zapisie.
                    this.form.password = "";
                    this.form.confirmPassword = "";
                    this.dialogVisible = false;
                    ElNotification.success({ title: "Saved", message: "Zmiany zapisane." });
                    await this.refresh();
                } catch (e: any) {
                    this.dialogErrors = getErrorMessages(e, "Nie udało się zapisać zmian.");
                } finally {
                    this.busy = false;
                }
            },
            async resetPasskeys(user: AdminUser) {
                try {
                    await ElMessageBox.confirm(`Remove all passkeys of ${user.userName}? The user's sessions end, and (if a passkey is required) a new one must be registered at the next sign in.`,
                        "Reset passkeys", { type: "warning", confirmButtonText: "Reset passkeys" });
                } catch {
                    return;
                }
                try {
                    await this.api().resetPasskeys(user.id);
                    await this.refresh();
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not reset passkeys.");
                }
            },
            async unlock(user: AdminUser) {
                try {
                    await this.api().unlock(user.id);
                    await this.refresh();
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Nie udało się odblokować konta.");
                }
            },
            async remove(user: AdminUser) {
                try {
                    await ElMessageBox.confirm(`Usunąć użytkownika '${user.userName}'? Tej operacji nie można cofnąć.`, "Delete user",
                        { type: "warning", confirmButtonText: "Delete" });
                } catch {
                    return;
                }
                try {
                    await this.api().delete(user.id);
                    await this.refresh();
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Nie udało się usunąć użytkownika.");
                }
            },
        },
    });
</script>

<style scoped>
    .useradmin .toolbar {
        display: flex;
        gap: 6px;
        padding: 6px 0;
    }

    .useradmin-error {
        margin-bottom: 8px;
    }

    .useradmin-hint {
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
    }

    .useradmin-buttons {
        display: flex;
        gap: 6px;
    }
</style>
