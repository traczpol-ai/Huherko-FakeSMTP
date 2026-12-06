<template>
    <div class="tlscert vfillpanel">
        <div class="toolbar">
            <el-button id="tls-refresh" icon="Refresh" :loading="loading" @click="refresh">Refresh</el-button>
            <el-button v-if="status && status.canRestore" id="tls-restore" :loading="restoring" @click="restore">
                Remove uploaded certificate
            </el-button>
        </div>

        <el-alert v-if="error" type="error" show-icon :title="error" class="tls-alert" @close="error = ''" />

        <div class="tls-body" v-loading="loading">
            <template v-if="status">
                <el-descriptions title="Current certificate" :column="2" border size="small" class="tls-section" id="tls-current">
                    <el-descriptions-item label="Source">
                        <span id="tls-current-source">{{ sourceLabel(status.source) }}</span>
                    </el-descriptions-item>
                    <el-descriptions-item label="Server host name">{{ status.hostName }}</el-descriptions-item>
                    <el-descriptions-item label="TLS mode">SMTP {{ status.tlsMode }}, POP3 {{ status.pop3TlsMode }}</el-descriptions-item>
                    <el-descriptions-item v-if="status.source === 'Uploaded'" label="After removal">{{ sourceLabel(status.fallbackSource) }}</el-descriptions-item>
                    <template v-if="status.certificate">
                        <el-descriptions-item label="Subject"><span id="tls-current-subject">{{ status.certificate.subject }}</span></el-descriptions-item>
                        <el-descriptions-item label="Issuer">{{ status.certificate.issuer }}</el-descriptions-item>
                        <el-descriptions-item label="Valid">
                            <span id="tls-current-validity" :class="{ 'tls-bad': status.certificate.isExpired, 'tls-warn': status.certificate.expiresSoon }">
                                {{ formatDate(status.certificate.notBefore) }} – {{ formatDate(status.certificate.notAfter) }}
                                ({{ status.certificate.isExpired ? "expired" : `${status.certificate.daysRemaining} days left` }})
                            </span>
                        </el-descriptions-item>
                        <el-descriptions-item label="DNS names">{{ status.certificate.dnsNames.length ? status.certificate.dnsNames.join(", ") : "—" }}</el-descriptions-item>
                        <el-descriptions-item label="Thumbprint (SHA-1)"><code id="tls-current-thumbprint">{{ status.certificate.thumbprint }}</code></el-descriptions-item>
                        <el-descriptions-item label="Key">{{ status.certificate.keyAlgorithm }}{{ status.certificate.keySize ? ` ${status.certificate.keySize} bit` : "" }}</el-descriptions-item>
                        <el-descriptions-item label="SHA-256" :span="2"><code class="tls-hash">{{ status.certificate.sha256Fingerprint }}</code></el-descriptions-item>
                    </template>
                </el-descriptions>
                <el-alert v-if="status.error" type="error" :closable="false" show-icon :title="status.error" class="tls-alert" id="tls-current-error" />
                <div id="tls-current-warnings">
                    <el-alert v-for="(w, i) in status.warnings" :key="i" type="warning" :closable="false" show-icon :title="w" class="tls-alert" />
                </div>

                <h4 class="tls-heading">Replace certificate</h4>
                <el-alert v-if="!status.canUpload" type="info" :closable="false" show-icon class="tls-alert" id="tls-locked"
                          title="Settings are locked (LockSettings, --nousersettings or read-only data directory), so the certificate cannot be changed here." />
                <el-form v-else label-width="160px" class="tls-form" @submit.prevent>
                    <el-form-item label="PFX file (.pfx, .p12)">
                        <input id="tls-pfx-file" ref="fileInput" type="file" accept=".pfx,.p12,application/x-pkcs12" @change="onFileChanged" />
                    </el-form-item>
                    <el-form-item label="PFX password">
                        <el-input id="tls-pfx-password" v-model="password" type="password" show-password autocomplete="new-password"
                                  placeholder="leave empty if the file has no password" @input="check = null" />
                    </el-form-item>
                    <el-form-item>
                        <el-button id="tls-check" :disabled="!file" :loading="checking" @click="validate">Check file</el-button>
                        <el-button id="tls-apply" type="primary" :disabled="!check || !check.valid" :loading="applying" @click="apply">
                            Use this certificate
                        </el-button>
                    </el-form-item>
                </el-form>

                <div v-if="check" id="tls-check-result" class="tls-section">
                    <el-alert v-for="(e, i) in check.errors" :key="'e' + i" type="error" :closable="false" show-icon :title="e" class="tls-alert tls-check-error" />
                    <el-alert v-if="check.valid" type="success" :closable="false" show-icon class="tls-alert" id="tls-check-ok"
                              title="The certificate can be used. Click “Use this certificate” to apply it; SMTP and IMAP restart with the new certificate." />
                    <el-alert v-for="(w, i) in check.warnings" :key="'w' + i" type="warning" :closable="false" show-icon :title="w" class="tls-alert" />
                    <el-descriptions v-if="check.certificate" title="Certificate in the file" :column="2" border size="small" id="tls-check-details">
                        <el-descriptions-item label="Subject"><span id="tls-check-subject">{{ check.certificate.subject }}</span></el-descriptions-item>
                        <el-descriptions-item label="Issuer">{{ check.certificate.issuer }}</el-descriptions-item>
                        <el-descriptions-item label="Valid">{{ formatDate(check.certificate.notBefore) }} – {{ formatDate(check.certificate.notAfter) }}</el-descriptions-item>
                        <el-descriptions-item label="DNS names">{{ check.certificate.dnsNames.length ? check.certificate.dnsNames.join(", ") : "—" }}</el-descriptions-item>
                        <el-descriptions-item label="Thumbprint (SHA-1)"><code id="tls-check-thumbprint">{{ check.certificate.thumbprint }}</code></el-descriptions-item>
                        <el-descriptions-item label="Chain">{{ check.certificate.chainCertificates }} intermediate certificate(s)</el-descriptions-item>
                    </el-descriptions>
                </div>

                <p class="tls-note">
                    The PFX password is used only to read the file and is never stored. The certificate is saved without a password in the
                    data directory, which only the service account and administrators can read. Changes are recorded in the audit log.
                </p>
            </template>
        </div>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox, ElNotification } from "element-plus";
    import TlsCertificateController, { TlsCertificateStatus, TlsCertificateUploadResult, TlsCertificateSource } from "@/ApiClient/TlsCertificateController";

    /** Certyfikat TLS serwera (ADR-047): podgląd i wymiana pliku PFX. Widoczne wyłącznie dla roli Administrator. */
    export default defineComponent({
        name: "TlsCertificatePanel",
        data() {
            return {
                status: null as TlsCertificateStatus | null,
                check: null as TlsCertificateUploadResult | null,
                file: null as File | null,
                password: "",
                loading: false,
                checking: false,
                applying: false,
                restoring: false,
                error: "",
            };
        },
        async mounted() {
            await this.refresh();
        },
        methods: {
            async refresh() {
                this.loading = true;
                this.error = "";
                try {
                    this.status = await new TlsCertificateController().get();
                } catch (e: any) {
                    this.error = this.describeError(e, "Could not load the certificate.");
                } finally {
                    this.loading = false;
                }
            },
            onFileChanged(event: Event) {
                const input = event.target as HTMLInputElement;
                this.file = input.files && input.files.length > 0 ? input.files[0] : null;
                this.check = null;
            },
            async validate() {
                if (!this.file) return;
                this.checking = true;
                try {
                    this.check = await new TlsCertificateController().validate(this.file, this.password);
                } catch (e: any) {
                    this.error = this.describeError(e, "Could not check the file.");
                } finally {
                    this.checking = false;
                }
            },
            async apply() {
                if (!this.file) return;
                this.applying = true;
                try {
                    const result = await new TlsCertificateController().upload(this.file, this.password);
                    this.check = result;
                    if (result.applied) {
                        ElNotification.success({ title: "TLS certificate replaced", message: result.certificate?.subject ?? "" });
                        this.clearForm();
                        if (result.status) {
                            // Serwer przeładowuje ustawienia asynchronicznie: pokazujemy stan zwrócony przez zmianę.
                            this.status = result.status;
                        } else {
                            await this.refresh();
                        }
                    }
                } catch (e: any) {
                    this.error = this.describeError(e, "Could not apply the certificate.");
                } finally {
                    this.applying = false;
                }
            },
            async restore() {
                if (!this.status) return;
                try {
                    await ElMessageBox.confirm(
                        `Remove the uploaded certificate? The server will use: ${this.sourceLabel(this.status.fallbackSource)}.`,
                        "Remove uploaded certificate", { confirmButtonText: "Remove", cancelButtonText: "Cancel", type: "warning" });
                } catch {
                    return;
                }

                this.restoring = true;
                try {
                    this.status = await new TlsCertificateController().restore();
                    ElNotification.success({ title: "Uploaded certificate removed", message: this.sourceLabel(this.status.source) });
                } catch (e: any) {
                    this.error = this.describeError(e, "Could not remove the certificate.");
                } finally {
                    this.restoring = false;
                }
            },
            clearForm() {
                this.password = "";
                this.file = null;
                this.check = null;
                const input = this.$refs.fileInput as HTMLInputElement | undefined;
                if (input) input.value = "";
            },
            sourceLabel(source: TlsCertificateSource): string {
                switch (source) {
                    case "Uploaded": return "uploaded in this panel";
                    case "Store": return "Windows certificate store (installer / configuration)";
                    case "File": return "file from configuration";
                    default: return "self-signed (generated by the server)";
                }
            },
            describeError(e: any, fallback: string): string {
                return e?.response?.data?.title || e?.message || fallback;
            },
            formatDate(value: string | null): string {
                return value ? new Date(value).toLocaleString() : "—";
            },
        },
    });
</script>

<style scoped>
    .tlscert {
        display: flex;
        flex-direction: column;
        min-height: 0;
    }

    .toolbar {
        display: flex;
        gap: 6px;
        padding: 6px 0;
    }

    .tls-body {
        flex: 1 1 auto;
        overflow: auto;
        min-height: 0;
        padding-right: 6px;
    }

    .tls-alert {
        margin-bottom: 6px;
    }

    .tls-section {
        margin-bottom: 12px;
    }

    .tls-heading {
        margin: 16px 0 8px;
    }

    .tls-form {
        max-width: 720px;
    }

    .tls-hash {
        word-break: break-all;
    }

    .tls-bad {
        color: var(--el-color-danger);
    }

    .tls-warn {
        color: var(--el-color-warning);
    }

    .tls-note {
        color: var(--el-text-color-secondary);
        font-size: 12px;
    }
</style>
