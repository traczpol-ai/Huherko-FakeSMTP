<template>
    <el-dialog :model-value="modelValue" title="Integrate with Microsoft Entra ID" width="640px" append-to-body destroy-on-close
               :close-on-click-modal="false" @update:model-value="close" @open="open">
        <div id="entra-setup" v-loading="loading">
            <el-alert v-for="(e, i) in errors" :key="i" type="error" :closable="false" show-icon class="entra-setup-alert" :title="e" />

            <template v-if="tenant">
                <el-alert type="success" :closable="false" show-icon class="entra-setup-alert"
                          :title="`The application was created in your tenant and &quot;${tenant.name}&quot; is ready.`" />
                <p>
                    Approve the application once for the whole organisation, so that nobody is asked at the first sign-in.
                    If Microsoft does not know the application yet, try again after a minute.
                </p>
                <p><a id="entra-setup-consent" class="el-button el-button--primary" :href="consentUrl" target="_blank" rel="noopener noreferrer">Approve at Microsoft</a></p>
                <p>Then link the accounts on this page. Only linked accounts can sign in with Microsoft.</p>
            </template>

            <template v-else-if="started">
                <p>
                    Your code: <strong id="entra-setup-code" class="entra-setup-code">{{ started.userCode }}</strong>
                    <a id="entra-setup-page" class="el-button el-button--primary" :href="started.verificationUri" target="_blank" rel="noopener noreferrer"
                       @click="copy(started.userCode)">Copy the code and open Microsoft</a>
                </p>
                <ol class="entra-setup-steps">
                    <li>Paste the code at Microsoft.</li>
                    <li>Sign in as Global Administrator or Cloud Application Administrator of your tenant. Your password stays at Microsoft.</li>
                    <li>
                        Approve <em>Register new applications</em> for <em>Microsoft Graph Command Line Tools</em>, the tool of Microsoft through which
                        the application is created. Do not tick the consent on behalf of your organisation.
                    </li>
                </ol>
                <p id="entra-setup-waiting" role="status">Waiting for Microsoft. This window continues by itself.</p>
                <p class="entra-setup-hint">If Microsoft says that this sign-in is blocked, press Back and use the command.</p>
                <el-button id="entra-setup-back" @click="back">Back</el-button>
            </template>

            <template v-else-if="info">
                <p>This application will be created in your Microsoft tenant, and the settings here are filled in:</p>
                <dl id="entra-setup-description" class="entra-setup-description">
                    <dt>Name</dt><dd>{{ appName || "Huherko FakeSMTP" }}</dd>
                    <dt>Who can sign in</dt><dd>only accounts of your organisation</dd>
                    <dt>Permissions</dt><dd>sign in, read the name and the e-mail address (openid, profile, email)</dd>
                    <dt>Client secret</dt><dd>none</dd>
                </dl>
                <el-form label-width="120px" @submit.prevent>
                    <el-form-item label="Button text"><el-input id="entra-setup-name" v-model="name" placeholder="Name on the sign-in button; empty = your domain" /></el-form-item>
                    <el-form-item label="Redirect URI">
                        <el-input id="entra-setup-redirect" v-model="redirectUri" placeholder="https://<this server>/api/account/entra/callback" />
                        <span class="entra-setup-hint">
                            The address under which people open this panel. Microsoft accepts only https, and http only for localhost.
                        </span>
                    </el-form-item>
                </el-form>

                <el-button v-if="info.codeSignInAvailable" id="entra-setup-start" type="primary" :loading="busy" :disabled="!command" @click="start">Connect</el-button>
                <p v-if="info.codeSignInAvailable">
                    <el-button id="entra-setup-other" link type="primary" @click="showCommand = !showCommand">Sign-in with a code is blocked in your organisation? Use a command</el-button>
                </p>

                <div v-if="showCommand || !info.codeSignInAvailable">
                    <ol class="entra-setup-steps">
                        <li>
                            Run this command in <a href="https://shell.azure.com" target="_blank" rel="noopener noreferrer">Azure Cloud Shell</a> (Bash).
                            Cloud Shell needs an Azure subscription; without one, use the Azure CLI on your computer.
                            <el-input id="entra-setup-command" :model-value="command" type="textarea" :rows="5" readonly placeholder="Enter the redirect URI first." />
                            <el-button size="small" :disabled="!command" @click="copy(command)">Copy</el-button>
                        </li>
                        <li>
                            Paste the last line that it prints:
                            <el-input id="entra-setup-result" v-model="result" placeholder="tenant=... client=..." />
                        </li>
                    </ol>
                    <el-button id="entra-setup-save" type="primary" :loading="busy" :disabled="!command || !parsed" @click="saveResult">Save</el-button>
                </div>
            </template>
        </div>
        <template #footer>
            <el-button id="entra-setup-close" @click="close">{{ tenant ? "Done" : "Cancel" }}</el-button>
        </template>
    </el-dialog>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElNotification } from "element-plus";
    import axios from "axios";
    import EntraController, { EntraSetupInfo, EntraSetupStarted, EntraTenant } from "@/ApiClient/EntraController";
    import { getErrorMessages } from "@/ApiClient/AccountController";
    import { parseSetupResult, setupAppName, setupCommand } from "@/components/utils/entraSetup";

    /** ADR-100: creates the application at Microsoft, by a sign-in with a code or with a command. */
    export default defineComponent({
        name: "EntraSetup",
        props: { modelValue: { type: Boolean, required: true } },
        emits: ["update:modelValue", "done"],
        data() {
            return {
                api: new EntraController(),
                info: null as EntraSetupInfo | null,
                started: null as EntraSetupStarted | null,
                tenant: null as EntraTenant | null,
                consentUrl: "",
                name: "",
                redirectUri: "",
                result: "",
                showCommand: false,
                loading: false,
                busy: false,
                errors: [] as string[],
                timer: 0,
            };
        },
        computed: {
            appName(): string { return setupAppName(this.redirectUri); },
            command(): string { return setupCommand(this.redirectUri); },
            parsed(): { tenantId: string; clientId: string } | null { return parseSetupResult(this.result); },
        },
        beforeUnmount() {
            this.stop();
        },
        methods: {
            async open() {
                this.started = this.tenant = this.info = null;
                this.errors = [];
                this.name = this.result = this.consentUrl = "";
                this.showCommand = false;
                this.loading = true;
                try {
                    this.info = await this.api.setupInfo();
                    this.redirectUri = this.info.redirectUri ?? "";
                } catch (e) {
                    this.errors = getErrorMessages(e, "Could not load the setup.");
                } finally {
                    this.loading = false;
                }
            },
            close() {
                this.stop();
                this.$emit("update:modelValue", false);
            },
            back() {
                this.stop();
                this.showCommand = true;
            },
            /** Ends the waiting, also on the server, so that a code that is still valid creates nothing. */
            stop() {
                window.clearTimeout(this.timer);
                const running = this.started;
                this.started = null;
                if (running && !this.tenant) {
                    this.api.cancelSetup(running.id).catch(() => { /* it expires by itself */ });
                }
            },
            async start() {
                this.busy = true;
                this.errors = [];
                try {
                    this.started = await this.api.startSetup(this.name || null, this.redirectUri);
                    this.wait(this.started);
                } catch (e) {
                    this.errors = getErrorMessages(e, "The setup could not be started.");
                } finally {
                    this.busy = false;
                }
            },
            wait(run: EntraSetupStarted) {
                this.timer = window.setTimeout(() => this.poll(run), run.interval * 1000);
            },
            async poll(run: EntraSetupStarted) {
                try {
                    const progress = await this.api.setupProgress(run.id);
                    if (progress.completed && progress.tenant) {
                        this.tenant = progress.tenant;
                        this.consentUrl = progress.consentUrl ?? "";
                        this.$emit("done");
                    } else if (this.started === run) {
                        this.wait(run);
                    }
                } catch (e) {
                    if (this.started !== run) return;
                    if (axios.isAxiosError(e) && !e.response) {
                        this.wait(run); // the connection was lost for a moment
                        return;
                    }
                    this.started = null;
                    this.showCommand = true;
                    this.errors = getErrorMessages(e, "The setup was interrupted. Start again.");
                }
            },
            async saveResult() {
                if (!this.parsed) return;
                this.busy = true;
                this.errors = [];
                try {
                    const uri = this.redirectUri.trim();
                    this.tenant = await this.api.createTenant({ name: this.name || "Microsoft", ...this.parsed, scopes: "openid profile email", redirectUri: uri, isEnabled: true });
                    this.consentUrl = `https://login.microsoftonline.com/${this.parsed.tenantId}/adminconsent?client_id=${this.parsed.clientId}&state=consent&redirect_uri=${encodeURIComponent(uri)}`;
                    this.$emit("done");
                } catch (e) {
                    this.errors = getErrorMessages(e, "Saving failed.");
                } finally {
                    this.busy = false;
                }
            },
            async copy(text: string) {
                try {
                    await navigator.clipboard.writeText(text);
                    ElNotification.success({ title: "Copied" });
                } catch {
                    ElNotification.warning({ title: "Copy", message: "Copying is not allowed here; select the text and copy it." });
                }
            },
        },
    });
</script>

<style scoped>
    #entra-setup-consent, #entra-setup-page { text-decoration: none; }
    .entra-setup-alert { margin-bottom: 8px; }
    .entra-setup-description { display: grid; grid-template-columns: max-content 1fr; gap: 4px 16px; margin: 0 0 16px; }
    .entra-setup-description dt { color: var(--el-text-color-secondary); }
    .entra-setup-description dd { margin: 0; overflow-wrap: anywhere; }
    .entra-setup-steps { padding-left: 20px; }
    .entra-setup-steps li { margin-bottom: 10px; }
    .entra-setup-code { font-size: 1.4em; letter-spacing: 2px; margin: 0 8px; }
    .entra-setup-hint { color: var(--el-text-color-secondary); font-size: 0.85em; line-height: 1.4; }
</style>
