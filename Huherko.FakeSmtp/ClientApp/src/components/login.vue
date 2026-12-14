<template>
    <div class="login-page">
        <el-card class="login-card" shadow="always">
            <template #header>
                <div class="login-header">
                    <brandlogo :height="35" />
                    <span v-if="isPasskeySetup">Set up a passkey</span>
                    <span v-else-if="isPasskeyStep">Confirm with your passkey</span>
                    <span v-else-if="isChangePassword">Change password</span>
                    <span v-else>Sign in</span>
                </div>
            </template>

            <template v-if="isPasskeySetup">
                <el-alert type="warning" :closable="false" show-icon class="login-alert"
                          title="An administrator requires a passkey for your account. Register one to continue." />
                <p class="login-hint">A passkey is a phishing-resistant second factor stored on your device (Windows Hello, Microsoft Authenticator, a password manager or a security key). You will confirm it with your fingerprint, face or PIN each time you sign in.</p>
                <el-alert v-if="supportProblem" type="error" :closable="false" show-icon class="login-alert" :title="supportProblem" />
                <el-form label-position="top" @submit.prevent="registerPasskey">
                    <el-form-item label="Passkey name" for="ps-name">
                        <el-input id="ps-name" v-model="passkeyName" maxlength="100" placeholder="e.g. Work laptop (Windows Hello)" />
                    </el-form-item>
                    <div class="login-buttons">
                        <el-button id="ps-register" type="primary" native-type="submit" :loading="busy"
                                   :disabled="!passkeyName.trim() || !!supportProblem">Register passkey</el-button>
                        <el-button @click="logout">Sign out</el-button>
                    </div>
                </el-form>
            </template>

            <template v-else-if="isPasskeyStep">
                <p class="login-hint">Use your passkey to finish signing in as <b>{{ userName }}</b>.</p>
                <el-alert v-if="supportProblem" type="error" :closable="false" show-icon class="login-alert" :title="supportProblem" />
                <div class="login-buttons">
                    <el-button id="passkey-retry" type="primary" :loading="busy" :disabled="!!supportProblem" @click="runPasskeyStep">Use passkey</el-button>
                    <el-button @click="cancelPasskeyStep">Cancel</el-button>
                </div>
            </template>

            <el-alert v-if="isChangePassword && forced" type="warning" :closable="false" show-icon class="login-alert"
                      title="You must change your password before continuing." />

            <el-alert v-if="setupRequired && !isChangePassword" type="info" :closable="false" show-icon class="login-alert"
                      title="There is no administrator yet.">
                <template #default>
                    Create the first account on the <a id="setup-link" href="setup">setup</a> page
                    (from this computer via localhost, or with the token from the file on the server).
                </template>
            </el-alert>

            <el-alert v-for="(e, i) in errors" :key="i" type="error" :closable="false" show-icon class="login-alert login-error"
                      :title="e" />

            <el-alert v-if="$route.query.entra" type="error" :closable="false" show-icon class="login-alert"
                      title="Microsoft sign-in was not completed. Ask an administrator to link your account." />
            <template v-if="!isChangePassword && !isPasskeySetup && !isPasskeyStep && entra.enabled">
                <el-button v-for="t in entra.tenants" :key="t.id" :id="'login-entra-' + t.id" class="login-entra" @click="signInWithMicrosoft(t.id)">
                    {{ entra.tenants.length > 1 ? "Sign in with Microsoft: " + t.name : "Sign in with Microsoft" }}
                </el-button>
            </template>

            <el-form v-if="!isChangePassword && !isPasskeySetup && !isPasskeyStep" label-position="top" @submit.prevent="submitLogin">
                <el-form-item label="User name" for="login-username">
                    <el-input id="login-username" v-model="userName" autocomplete="username" name="username" autofocus />
                </el-form-item>
                <el-form-item label="Password" for="login-password">
                    <el-input id="login-password" v-model="password" type="password" autocomplete="current-password" name="password" show-password />
                </el-form-item>
                <el-button id="login-submit" type="primary" native-type="submit" :loading="busy" :disabled="!userName || !password">Sign in</el-button>
            </el-form>

            <el-form v-else-if="isChangePassword" label-position="top" @submit.prevent="submitChangePassword">
                <el-form-item label="Current password" for="cp-current">
                    <el-input id="cp-current" v-model="currentPassword" type="password" autocomplete="current-password" show-password />
                </el-form-item>
                <el-form-item label="New password" for="cp-new">
                    <el-input id="cp-new" v-model="newPassword" type="password" autocomplete="new-password" show-password />
                </el-form-item>
                <el-form-item label="Confirm new password" for="cp-confirm">
                    <el-input id="cp-confirm" v-model="confirmPassword" type="password" autocomplete="new-password" show-password />
                </el-form-item>
                <div class="login-buttons">
                    <el-button id="cp-submit" type="primary" native-type="submit" :loading="busy"
                               :disabled="!currentPassword || !newPassword || !confirmPassword">Change password</el-button>
                    <el-button v-if="!forced" @click="goBack">Cancel</el-button>
                    <el-button v-else @click="logout">Sign out</el-button>
                </div>
            </el-form>

            <div class="login-footer" id="login-attribution">
                Oparte na {{ branding.upstreamName }} ({{ branding.upstreamLicense }}).
                <el-link id="login-about-link" type="info" @click="aboutVisible = true">O programie i licencja</el-link>
            </div>
        </el-card>
        <aboutdialog v-model="aboutVisible" />
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import AccountController, { getErrorMessages } from "@/ApiClient/AccountController";
    import EntraController, { EntraStatus } from "@/ApiClient/EntraController";
    import { getAccount, setAccount } from "@/AccountState";
    import AboutDialog from "@/components/aboutdialog.vue";
    import BrandLogo from "@/components/brandlogo.vue";
    import branding from "@/branding";
    import PasskeysController from "@/ApiClient/PasskeysController";
    import { createPasskeyCredential, describePasskeyError, getPasskeyAssertion, passkeySupportProblem } from "@/webauthn";

    /** Strona logowania i zmiany hasła (etap 3c). */
    export default defineComponent({
        name: "LoginPage",
        components: { aboutdialog: AboutDialog, brandlogo: BrandLogo },
        data() {
            return {
                branding,
                aboutVisible: false,
                userName: "",
                password: "",
                currentPassword: "",
                newPassword: "",
                confirmPassword: "",
                busy: false,
                errors: [] as string[],
                setupRequired: false,
                entra: { enabled: false, localLoginEnabled: true, tenants: [] } as EntraStatus,
                forced: false,
                passkeyName: "",
                passkeyTicket: "" as string,
                passkeyOptions: null as any,
                supportProblem: passkeySupportProblem(),
            };
        },
        computed: {
            isChangePassword(): boolean {
                return this.$route.path === "/change-password";
            },
            isPasskeySetup(): boolean {
                return this.$route.path === "/passkey-setup";
            },
            isPasskeyStep(): boolean {
                return !!this.passkeyTicket;
            },
            redirectTarget(): string {
                const r = this.$route.query.redirect;
                const target = typeof r === "string" ? r : "/";
                // Tylko ścieżki wewnątrz SPA (bez otwartego przekierowania).
                return target.startsWith("/") && !target.startsWith("//") && target !== "/login" ? target : "/";
            },
        },
        watch: {
            "$route.path"() {
                this.errors = [];
                this.refresh();
            },
        },
        async mounted() {
            await this.refresh();
        },
        methods: {
            async refresh() {
                try {
                    // Odświeża też cookie z tokenem antiforgery dla bieżącej tożsamości.
                    const account = await getAccount(true);
                    this.setupRequired = account.setupRequired;
                    this.forced = account.mustChangePassword;
                    this.entra = await new EntraController().status();
                } catch (e) {
                    this.errors = getErrorMessages(e, "Failed to connect to the server.");
                }
            },
            async submitLogin() {
                this.busy = true;
                this.errors = [];
                try {
                    const account = await new AccountController().login(this.userName, this.password);
                    this.password = "";
                    if (account.passkeyRequired && account.passkeyTicket) {
                        // ADR-076: hasło poprawne, sesji jeszcze nie ma; drugi krok to passkey.
                        this.passkeyTicket = account.passkeyTicket;
                        this.passkeyOptions = account.passkeyOptions;
                        this.busy = false;
                        await this.runPasskeyStep();
                        return;
                    }
                    this.finishSignIn(account);
                } catch (e) {
                    this.password = "";
                    this.errors = getErrorMessages(e, "Sign-in failed.");
                    await this.refresh();
                } finally {
                    this.busy = false;
                }
            },
            finishSignIn(account: any) {
                setAccount(account);
                if (account.mustChangePassword) {
                    this.$router.replace({ path: "/change-password", query: { redirect: this.redirectTarget } });
                } else if (account.passkeyEnrollmentRequired) {
                    this.$router.replace({ path: "/passkey-setup", query: { redirect: this.redirectTarget } });
                } else {
                    this.$router.replace(this.redirectTarget);
                }
            },
            async runPasskeyStep() {
                this.busy = true;
                this.errors = [];
                try {
                    const credential = await getPasskeyAssertion(this.passkeyOptions);
                    const account = await new PasskeysController().loginWithPasskey(this.passkeyTicket, credential);
                    this.passkeyTicket = "";
                    this.passkeyOptions = null;
                    this.finishSignIn(account);
                } catch (e: any) {
                    if (e?.response) {
                        // Serwer odrzucił odpowiedź: wyzwanie jest jednorazowe, trzeba zacząć od hasła.
                        this.errors = getErrorMessages(e, "Passkey sign-in failed.");
                        this.cancelPasskeyStep(false);
                        await this.refresh();
                    } else {
                        this.errors = [describePasskeyError(e)];
                    }
                } finally {
                    this.busy = false;
                }
            },
            cancelPasskeyStep(clearErrors = true) {
                this.passkeyTicket = "";
                this.passkeyOptions = null;
                if (clearErrors) {
                    this.errors = [];
                }
            },
            async registerPasskey() {
                this.busy = true;
                this.errors = [];
                try {
                    const controller = new PasskeysController();
                    const options = await controller.options();
                    const credential = await createPasskeyCredential(options);
                    await controller.register(this.passkeyName.trim(), credential);
                    // Sesja była ograniczona; po rejestracji odświeżamy stan i wchodzimy do panelu.
                    const account = await getAccount(true);
                    this.passkeyName = "";
                    this.$router.replace(account.passkeyEnrollmentRequired ? "/passkey-setup" : this.redirectTarget);
                } catch (e: any) {
                    this.errors = e?.response ? getErrorMessages(e, "Passkey registration failed.") : [describePasskeyError(e)];
                } finally {
                    this.busy = false;
                }
            },
            async submitChangePassword() {
                this.busy = true;
                this.errors = [];
                try {
                    const account = await new AccountController().changePassword(this.currentPassword, this.newPassword, this.confirmPassword);
                    setAccount(account);
                    this.currentPassword = this.newPassword = this.confirmPassword = "";
                    this.$router.replace(this.redirectTarget);
                } catch (e: any) {
                    if (e?.response?.status === 401) {
                        window.location.hash = "#/login";
                        window.location.reload();
                        return;
                    }
                    this.errors = getErrorMessages(e, "Password change failed.");
                    await this.refresh();
                } finally {
                    this.busy = false;
                }
            },
            signInWithMicrosoft(tenantId: string) {
                window.location.href = "api/account/entra/login?tenant=" + encodeURIComponent(tenantId);
            },
            goBack() {
                this.$router.replace(this.redirectTarget);
            },
            async logout() {
                try {
                    await new AccountController().logout();
                } finally {
                    setAccount(null);
                    window.location.hash = "#/login";
                    window.location.reload();
                }
            },
        },
    });
</script>

<style scoped>
    .login-page {
        display: flex;
        justify-content: center;
        align-items: flex-start;
        padding: 10vh 16px 16px 16px;
        min-height: 100%;
        width: 100%;
        flex: 1 1 auto;
        overflow: auto;
        box-sizing: border-box;
    }

    .login-card {
        width: 100%;
        max-width: 26rem;
    }

    .login-header {
        display: flex;
        align-items: center;
        gap: 12px;
        font-size: 1.2em;
    }

    .login-alert {
        margin-bottom: 12px;
    }

    .login-entra {
        width: 100%;
        margin-bottom: 12px;
    }

    .login-hint {
        margin: 0 0 12px 0;
        color: var(--el-text-color-secondary);
        font-size: 0.9em;
    }

    .login-buttons {
        display: flex;
        gap: 8px;
    }
    .login-footer {
        margin-top: 16px;
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
        display: flex;
        gap: 6px;
        flex-wrap: wrap;
        align-items: center;
    }
</style>
