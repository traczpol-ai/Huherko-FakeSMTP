<template>
    <div class="passkeysettings vfillpanel" v-loading="loading">
        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon :title="e" class="ps-alert" @close="errors = []" />
        <el-alert v-if="message" type="success" show-icon :title="message" class="ps-alert" @close="message = ''" />

        <h4>Passkeys (phishing-resistant MFA)</h4>
        <el-alert type="info" :closable="false" show-icon class="ps-alert"
                  title="A passkey is a second sign-in factor for local accounts. It never applies to administrators, Microsoft Entra ID accounts, API tokens. Mail clients (IMAP, POP3, SMTP) cannot use a password for these accounts; they sign in with OAuth2 and an API token." />

        <el-form v-if="settings" label-width="260px" class="ps-form" @submit.prevent>
            <el-form-item label="Require a passkey for all local users">
                <el-switch id="ps-global" v-model="settings.requireForAllLocalUsers" :loading="saving" @change="save" />
                <span class="ps-hint">Applies to every enabled local account with the User role.</span>
            </el-form-item>
            <el-form-item label="Device-bound passkeys only">
                <el-tag id="ps-devicebound" :type="settings.deviceBoundOnly ? 'success' : 'warning'">{{ settings.deviceBoundOnly ? "On" : "Off (synced passkeys accepted)" }}</el-tag>
                <span class="ps-hint">Read-only; server setting <code>Passkeys:RequireDeviceBound</code> (default on).</span>
            </el-form-item>
        </el-form>

        <p class="ps-rule" id="ps-rule">
            An account needs a passkey when this global switch is on <b>or</b> when it is required for that single user
            (Users, Edit, "Require a passkey"). Turning the global switch off leaves the per-user requirements in place.
        </p>
        <ul v-if="settings" class="ps-stats" id="ps-stats">
            <li>Local users with the User role: <b>{{ settings.localUsers }}</b></li>
            <li>Required individually (per-user flag): <b>{{ settings.usersRequiredIndividually }}</b></li>
            <li>Required and without a usable passkey yet: <b>{{ settings.usersWithoutPasskey }}</b>
                (they see the "Set up a passkey" page at their next sign-in and can do nothing else until they register one)</li>
        </ul>
        <p class="ps-rule">Switching the global requirement on ends the open web sessions of local users, so everyone signs in again with a passkey.</p>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox } from "element-plus";
    import axios from "axios";
    import { getErrorMessages } from "@/ApiClient/AccountController";

    interface PasskeySettings {
        requireForAllLocalUsers: boolean;
        deviceBoundOnly: boolean;
        localUsers: number;
        usersWithoutPasskey: number;
        usersRequiredIndividually: number;
        sessionsEnded: number;
    }

    /** Globalne wymaganie passkey (ADR-078): zakładka Passkeys w oknie Settings. */
    export default defineComponent({
        name: "PasskeySettingsPanel",
        data() {
            return { settings: null as PasskeySettings | null, loading: false, saving: false, errors: [] as string[], message: "" };
        },
        async mounted() {
            await this.load();
        },
        methods: {
            async load() {
                this.loading = true;
                try {
                    this.settings = (await axios.get("api/admin/passkeys/settings")).data as PasskeySettings;
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not load the passkey settings.");
                } finally {
                    this.loading = false;
                }
            },
            async save() {
                if (!this.settings) {
                    return;
                }
                const wanted = this.settings.requireForAllLocalUsers;
                if (wanted) {
                    try {
                        await ElMessageBox.confirm("Require a passkey for all local users? Their open sessions end and each user must register a passkey at the next sign in.",
                            "Require passkeys", { type: "warning", confirmButtonText: "Require" });
                    } catch {
                        this.settings.requireForAllLocalUsers = false;
                        return;
                    }
                }
                this.saving = true;
                try {
                    this.settings = (await axios.put("api/admin/passkeys/settings", { requireForAllLocalUsers: wanted })).data as PasskeySettings;
                    this.errors = [];
                    this.message = wanted ? `Passkey required for all local users. ${this.settings.sessionsEnded} session(s) ended.` : "Global passkey requirement turned off.";
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not save the passkey settings.");
                    await this.load();
                } finally {
                    this.saving = false;
                }
            },
        },
    });
</script>

<style scoped>
    .passkeysettings { padding: 8px 12px; overflow: auto; flex-direction: column; justify-content: flex-start; }
    .ps-alert { margin-bottom: 12px; }
    .ps-hint { margin-left: 12px; color: var(--el-text-color-secondary); font-size: 0.9em; }
    .ps-rule { color: var(--el-text-color-secondary); font-size: 0.9em; }
    .ps-stats { font-size: 0.95em; }
</style>
