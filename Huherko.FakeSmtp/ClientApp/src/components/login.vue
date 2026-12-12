<template>
    <div class="login-page">
        <el-card class="login-card" shadow="always">
            <template #header>
                <div class="login-header">
                    <brandlogo :height="35" />
                    <span v-if="isChangePassword">Change password</span>
                    <span v-else>Sign in</span>
                </div>
            </template>

            <el-alert v-if="isChangePassword && forced" type="warning" :closable="false" show-icon class="login-alert"
                      title="Musisz zmienić hasło przed dalszą pracą." />

            <el-alert v-if="setupRequired && !isChangePassword" type="info" :closable="false" show-icon class="login-alert"
                      title="Nie ma jeszcze administratora.">
                <template #default>
                    Utwórz pierwsze konto na stronie <a id="setup-link" href="setup">setup</a>
                    (z tego komputera przez localhost albo z tokenem z pliku na serwerze).
                </template>
            </el-alert>

            <el-alert v-for="(e, i) in errors" :key="i" type="error" :closable="false" show-icon class="login-alert login-error"
                      :title="e" />

            <el-alert v-if="$route.query.entra" type="error" :closable="false" show-icon class="login-alert"
                      title="Microsoft sign-in was not completed. Ask an administrator to link your account." />
            <template v-if="!isChangePassword && entra.enabled">
                <el-button v-for="t in entra.tenants" :key="t.id" :id="'login-entra-' + t.id" class="login-entra" @click="signInWithMicrosoft(t.id)">
                    {{ entra.tenants.length > 1 ? "Sign in with Microsoft: " + t.name : "Sign in with Microsoft" }}
                </el-button>
            </template>

            <el-form v-if="!isChangePassword" label-position="top" @submit.prevent="submitLogin">
                <el-form-item label="User name" for="login-username">
                    <el-input id="login-username" v-model="userName" autocomplete="username" name="username" autofocus />
                </el-form-item>
                <el-form-item label="Password" for="login-password">
                    <el-input id="login-password" v-model="password" type="password" autocomplete="current-password" name="password" show-password />
                </el-form-item>
                <el-button id="login-submit" type="primary" native-type="submit" :loading="busy" :disabled="!userName || !password">Sign in</el-button>
            </el-form>

            <el-form v-else label-position="top" @submit.prevent="submitChangePassword">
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
            };
        },
        computed: {
            isChangePassword(): boolean {
                return this.$route.path === "/change-password";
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
                    this.errors = getErrorMessages(e, "Nie udało się połączyć z serwerem.");
                }
            },
            async submitLogin() {
                this.busy = true;
                this.errors = [];
                try {
                    const account = await new AccountController().login(this.userName, this.password);
                    setAccount(account);
                    this.password = "";
                    this.$router.replace(account.mustChangePassword
                        ? { path: "/change-password", query: { redirect: this.redirectTarget } }
                        : this.redirectTarget);
                } catch (e) {
                    this.password = "";
                    this.errors = getErrorMessages(e, "Logowanie nie powiodło się.");
                    await this.refresh();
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
                    this.errors = getErrorMessages(e, "Zmiana hasła nie powiodła się.");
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
