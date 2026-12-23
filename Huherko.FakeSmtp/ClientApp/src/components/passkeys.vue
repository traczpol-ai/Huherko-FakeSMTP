<template>
    <el-dialog :model-value="modelValue" @update:model-value="$emit('update:modelValue', $event)" title="Passkeys" width="720px"
               append-to-body destroy-on-close id="passkeys-dialog" @open="load">
        <template #header="{ titleId, titleClass }"><span :id="titleId" :class="titleClass">Passkeys</span><helplink article="passkeys" /></template>
        <div v-loading="loading">
            <el-alert v-for="(e, i) in errors" :key="'e' + i" type="error" show-icon :closable="false" class="passkeys-alert passkeys-error" :title="e" />

            <template v-if="info && !info.eligible">
                <p class="passkeys-hint" id="passkeys-not-eligible">
                    Passkeys are available only for local accounts with the User role. Administrators and Microsoft sign-in accounts do not use them.
                </p>
            </template>
            <template v-else>
                <p class="passkeys-hint">
                    A passkey is a phishing-resistant second factor. When an administrator requires it, you sign in with your password and then confirm
                    with the passkey (Windows Hello, Microsoft Authenticator, a password manager or a security key). IMAP, POP3, SMTP sign-in and API tokens
                    do not use passkeys.
                </p>
                <el-alert v-if="info && info.required" type="info" show-icon :closable="false" class="passkeys-alert"
                          title="An administrator requires a passkey for your account." />
                <el-alert v-if="info && info.deviceBoundOnly" type="info" show-icon :closable="false" class="passkeys-alert"
                          title="This server accepts only device-bound passkeys (Windows Hello, Microsoft Authenticator on this phone, security keys), not passkeys synced between devices. Synced passkeys registered earlier no longer work; add a device-bound one and remove them." />
                <el-alert v-if="supportProblem" type="warning" show-icon :closable="false" class="passkeys-alert" :title="supportProblem" />

                <el-form inline @submit.prevent="add" class="passkeys-form">
                    <el-form-item label="Name">
                        <el-input id="passkeys-name" v-model="name" maxlength="100" placeholder="e.g. Work laptop (Windows Hello)" />
                    </el-form-item>
                    <el-form-item>
                        <el-button id="passkeys-add" type="primary" native-type="submit" :loading="busy"
                                   :disabled="!name.trim() || !!supportProblem">Add passkey</el-button>
                    </el-form-item>
                </el-form>

                <el-table :data="info ? info.passkeys : []" size="small" class="passkeys-table" empty-text="No passkeys registered.">
                    <el-table-column prop="name" label="Name" min-width="160" />
                    <el-table-column label="Type" width="190">
                        <template #default="scope">
                            <el-tag size="small" :type="scope.row.synced ? (info && info.deviceBoundOnly ? 'danger' : 'warning') : 'success'"
                                    :title="scope.row.synced && info && info.deviceBoundOnly ? 'Not accepted: this server allows only device-bound passkeys. Remove it and add a device-bound one.' : ''">{{ scope.row.synced ? (info && info.deviceBoundOnly ? "Synced (not accepted)" : "Synced") : "Device-bound" }}</el-tag>
                        </template>
                    </el-table-column>
                    <el-table-column label="Added" width="170">
                        <template #default="scope">{{ formatDate(scope.row.createdAt) }}</template>
                    </el-table-column>
                    <el-table-column label="Last used" width="170">
                        <template #default="scope">{{ formatDate(scope.row.lastUsedAt) }}</template>
                    </el-table-column>
                    <el-table-column width="100">
                        <template #default="scope">
                            <el-button size="small" type="danger" class="passkeys-remove" @click="remove(scope.row)">Remove</el-button>
                        </template>
                    </el-table-column>
                </el-table>
            </template>
        </div>
        <template #footer>
            <el-button @click="$emit('update:modelValue', false)">Close</el-button>
        </template>
    </el-dialog>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox } from "element-plus";
    import PasskeysController, { PasskeyInfo, PasskeyList } from "@/ApiClient/PasskeysController";
    import { getErrorMessages } from "@/ApiClient/AccountController";
    import { createPasskeyCredential, describePasskeyError, passkeySupportProblem } from "@/webauthn";

    /** Własne passkeys (WebAuthn) konta lokalnego (ADR-076). */
    export default defineComponent({
        name: "UserPasskeys",
        props: { modelValue: { type: Boolean, required: true } },
        emits: ["update:modelValue"],
        data() {
            return {
                info: null as PasskeyList | null,
                loading: false,
                busy: false,
                errors: [] as string[],
                name: "",
                supportProblem: passkeySupportProblem(),
            };
        },
        methods: {
            formatDate(value: string | null): string {
                return value ? new Date(value).toLocaleString() : "—";
            },
            async load() {
                this.loading = true;
                try {
                    this.info = await new PasskeysController().list();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not load passkeys.");
                } finally {
                    this.loading = false;
                }
            },
            async add() {
                this.busy = true;
                this.errors = [];
                try {
                    const controller = new PasskeysController();
                    const credential = await createPasskeyCredential(await controller.options());
                    await controller.register(this.name.trim(), credential);
                    this.name = "";
                    this.info = await controller.list();
                } catch (e: any) {
                    this.errors = e?.response ? getErrorMessages(e, "Passkey registration failed.") : [describePasskeyError(e)];
                } finally {
                    this.busy = false;
                }
            },
            async remove(passkey: PasskeyInfo) {
                try {
                    await ElMessageBox.confirm(`Remove passkey "${passkey.name}"?`, "Remove passkey", { type: "warning", confirmButtonText: "Remove" });
                } catch {
                    return;
                }
                try {
                    await new PasskeysController().remove(passkey.id);
                    this.info = await new PasskeysController().list();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not remove the passkey.");
                }
            },
        },
    });
</script>

<style scoped>
    .passkeys-alert { margin-bottom: 12px; }
    .passkeys-hint { color: var(--el-text-color-secondary); font-size: 0.9em; margin-top: 0; }
    .passkeys-table { width: 100%; }
</style>
