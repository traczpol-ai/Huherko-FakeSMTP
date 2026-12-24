<template>
    <div class="listeneradmin vfillpanel">
        <div class="toolbar">
            <el-button id="listeners-new" type="primary" icon="Plus" @click="openCreate">New listener</el-button>
            <el-button icon="Refresh" title="Refresh" @click="refresh" :loading="loading"></el-button>
        </div>

        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon class="listeners-error" :title="e" @close="errors = []" />
        <p class="listeners-hint">
            The default SMTP/IMAP/POP3 listeners come from the settings (Settings, command line or environment variables) and are changed there.
            Additional ports are added here. Every change is validated and started first; if the port does not come up, the previous configuration keeps running.
        </p>

        <el-table id="listeners-table" :data="listeners" v-loading="loading" stripe class="fill" empty-text="No listeners" row-key="id">
            <el-table-column prop="name" label="Name" min-width="150">
                <template #default="scope">
                    <span class="listener-name">{{ scope.row.name }}</span>
                    <el-tag v-if="scope.row.managedBySettings" size="small" type="info" class="listener-default">Settings</el-tag>
                </template>
            </el-table-column>
            <el-table-column prop="protocol" label="Protocol" width="90" />
            <el-table-column label="Address" min-width="150">
                <template #default="scope">{{ scope.row.bindAddress }}</template>
            </el-table-column>
            <el-table-column label="Port" width="80">
                <template #default="scope">{{ scope.row.port || "auto" }}</template>
            </el-table-column>
            <el-table-column prop="tlsMode" label="TLS" width="100" />
            <el-table-column label="Status" min-width="220">
                <template #default="scope">
                    <el-tag :type="statusType(scope.row.status)" size="small" class="listener-status">{{ scope.row.status }}</el-tag>
                    <span v-if="scope.row.listeningEndpoints.length" class="listener-endpoints">{{ scope.row.listeningEndpoints.join(", ") }}</span>
                    <div v-if="scope.row.lastError" class="listener-lasterror">{{ scope.row.lastError }}</div>
                </template>
            </el-table-column>
            <el-table-column label="" width="190">
                <template #default="scope">
                    <template v-if="!scope.row.managedBySettings">
                        <el-button size="small" class="listener-edit" @click="openEdit(scope.row)">Edit</el-button>
                        <el-button size="small" type="danger" class="listener-delete" @click="remove(scope.row)">Delete</el-button>
                    </template>
                    <span v-else class="listener-readonly">Change in Settings</span>
                </template>
            </el-table-column>
        </el-table>

        <el-dialog v-model="dialogVisible" :title="editing ? `Edit ${editing.name}` : 'New listener'" width="520px" append-to-body destroy-on-close id="listener-dialog">
            <el-alert v-if="dialogError" type="error" :closable="false" show-icon class="listeners-error listener-dialog-error" :title="dialogError" />
            <el-alert v-if="rolledBackInfo" type="warning" :closable="false" show-icon class="listener-rolledback" :title="rolledBackInfo" />
            <el-form label-position="top" @submit.prevent="submit">
                <el-form-item label="Name" :error="fieldErrors.name">
                    <el-input id="listener-name" v-model="form.name" autocomplete="off" placeholder="Partner SMTP" />
                </el-form-item>
                <el-form-item label="Protocol" :error="fieldErrors.protocol">
                    <el-radio-group id="listener-protocol" v-model="form.protocol" @change="onProtocolChange">
                        <el-radio value="SMTP">SMTP</el-radio>
                        <el-radio value="IMAP">IMAP</el-radio>
                        <el-radio value="POP3">POP3</el-radio>
                    </el-radio-group>
                </el-form-item>
                <el-form-item label="Bind address" :error="fieldErrors.bindAddress">
                    <el-input id="listener-address" v-model="form.bindAddress" autocomplete="off" placeholder="127.0.0.1, 0.0.0.0, :: or an IP of this machine" />
                </el-form-item>
                <el-form-item label="Port" :error="fieldErrors.port">
                    <el-input-number id="listener-port" v-model="form.port" :min="1" :max="65535" :controls="false" />
                </el-form-item>
                <el-form-item label="TLS" :error="fieldErrors.tlsMode">
                    <el-select id="listener-tls" v-model="form.tlsMode">
                        <el-option value="None" label="None" />
                        <el-option value="StartTls" :label="form.protocol === 'POP3' ? 'STLS (StartTls)' : 'STARTTLS'" />
                        <el-option value="ImplicitTls" label="Implicit TLS" />
                    </el-select>
                </el-form-item>
                <el-form-item>
                    <el-checkbox id="listener-enabled" v-model="form.enabled">Enabled</el-checkbox>
                </el-form-item>
                <div class="listener-buttons">
                    <el-button id="listener-submit" type="primary" native-type="submit" :loading="busy">Save</el-button>
                    <el-button id="listener-validate" @click="validate" :loading="validating">Check</el-button>
                    <el-button @click="dialogVisible = false">Cancel</el-button>
                </div>
                <div v-if="validateOk" class="listener-validate-ok">{{ validateOk }}</div>
            </el-form>
        </el-dialog>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox, ElNotification } from "element-plus";
    import ListenersController, { ListenerInput, ListenerState, toListenerError } from "@/ApiClient/ListenersController";
    import HubConnectionManager from "@/HubConnectionManager";
    import { encryptionRiskOptions, encryptionRiskText, encryptionRiskTitle } from "./utils/mailEncryption";

    /** ADR-099: passwords go over IMAP and POP3, so a new listener is encrypted. */
    const defaultTls: Record<string, string> = { SMTP: "None", IMAP: "StartTls", POP3: "StartTls" };
    const defaultPorts: Record<string, number> = { SMTP: 2525, IMAP: 1143, POP3: 1110 };

    function emptyForm(): ListenerInput {
        return { name: "", protocol: "SMTP", bindAddress: "127.0.0.1", port: defaultPorts.SMTP, enabled: true, tlsMode: "None" };
    }

    /** Listenery SMTP/IMAP/POP3 (etap 11b, ADR-031). Widoczne tylko dla roli Administrator. */
    export default defineComponent({
        name: "ListenerAdmin",
        props: {
            connection: { type: Object as () => HubConnectionManager | null, default: null },
        },
        data() {
            return {
                listeners: [] as ListenerState[],
                loading: false,
                busy: false,
                validating: false,
                errors: [] as string[],
                dialogVisible: false,
                editing: null as ListenerState | null,
                form: emptyForm(),
                fieldErrors: {} as Record<string, string>,
                dialogError: "",
                rolledBackInfo: "",
                validateOk: "",
            };
        },
        async mounted() {
            this.connection?.on("serverchanged", this.refresh);
            await this.refresh();
        },
        unmounted() {
            (this.connection as any)?._connection?.off("serverchanged", this.refresh);
        },
        methods: {
            api() {
                return new ListenersController();
            },
            statusType(status: string): string {
                switch (status) {
                    case "Running": return "success";
                    case "Failed": return "danger";
                    case "Disabled": return "info";
                    default: return "warning";
                }
            },
            async refresh() {
                this.loading = true;
                try {
                    this.listeners = await this.api().list();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = [toListenerError(e, "Failed to load listeners.").message];
                } finally {
                    this.loading = false;
                }
            },
            resetMessages() {
                this.fieldErrors = {};
                this.dialogError = "";
                this.rolledBackInfo = "";
                this.validateOk = "";
            },
            openCreate() {
                this.editing = null;
                this.form = emptyForm();
                this.resetMessages();
                this.dialogVisible = true;
            },
            openEdit(listener: ListenerState) {
                this.editing = listener;
                this.form = {
                    name: listener.name,
                    protocol: listener.protocol,
                    bindAddress: listener.bindAddress ?? "",
                    port: listener.port,
                    enabled: listener.enabled,
                    tlsMode: listener.tlsMode,
                };
                this.resetMessages();
                this.dialogVisible = true;
            },
            onProtocolChange() {
                if (!this.editing && Object.values(defaultPorts).includes(this.form.port ?? -1)) {
                    this.form.port = defaultPorts[this.form.protocol];
                }
                if (!this.editing) {
                    this.form.tlsMode = defaultTls[this.form.protocol];
                }
            },
            input(): ListenerInput {
                return { ...this.form, expectedVersion: this.editing?.version };
            },
            showError(e: any, fallback: string) {
                const error = toListenerError(e, fallback);
                this.fieldErrors = error.fieldErrors;
                this.dialogError = error.message;
                this.rolledBackInfo = error.rolledBack === true && this.editing
                    ? "The previous configuration of this listener is still running (change rolled back)."
                    : error.rolledBack === false ? "Failed to restore the previous configuration; check the listener state." : "";
            },
            async validate() {
                this.validating = true;
                this.resetMessages();
                try {
                    await this.api().validate(this.input(), this.editing?.id);
                    this.validateOk = "OK: the configuration is valid and the port can be bound.";
                } catch (e: any) {
                    this.showError(e, "The configuration is invalid.");
                } finally {
                    this.validating = false;
                }
            },
            /** An IMAP or POP3 listener without TLS is saved only when the administrator accepts the risk. */
            async acceptsRisk(): Promise<boolean> {
                const mail = this.form.protocol !== "SMTP";
                const wasOpen = this.editing !== null && this.editing.protocol !== "SMTP" && this.editing.tlsMode === "None";
                if (!mail || this.form.tlsMode !== "None" || wasOpen) return true;
                try {
                    await ElMessageBox.confirm(encryptionRiskText([this.form.protocol]), encryptionRiskTitle, encryptionRiskOptions);
                    return true;
                } catch {
                    return false;
                }
            },
            async submit() {
                if (!await this.acceptsRisk()) return;
                this.busy = true;
                this.resetMessages();
                try {
                    if (this.editing) {
                        await this.api().update(this.editing.id, this.input());
                    } else {
                        await this.api().create(this.input());
                    }
                    this.dialogVisible = false;
                    ElNotification.success({ title: "Saved", message: "Listener saved and started." });
                    await this.refresh();
                } catch (e: any) {
                    this.showError(e, "Failed to save the listener.");
                    if (e?.response?.status === 409) {
                        await this.refresh();
                    }
                } finally {
                    this.busy = false;
                }
            },
            async remove(listener: ListenerState) {
                try {
                    await ElMessageBox.confirm(`Delete listener '${listener.name}' (${listener.protocol} ${listener.bindAddress}:${listener.port})? The port will be closed.`,
                        "Delete listener", { type: "warning", confirmButtonText: "Delete" });
                } catch {
                    return;
                }
                try {
                    await this.api().delete(listener.id, listener.version);
                    await this.refresh();
                } catch (e: any) {
                    this.errors = [toListenerError(e, "Failed to delete the listener.").message];
                    await this.refresh();
                }
            },
        },
    });
</script>

<style scoped>
    .listeneradmin {
        display: flex;
        flex-direction: column;
        min-height: 0;
    }

    .listeneradmin #listeners-table {
        flex: 1 1 auto;
        min-height: 0;
        width: 100%;
    }

    .listeneradmin .toolbar {
        display: flex;
        gap: 6px;
        padding: 6px 0;
    }

    .listeners-error, .listener-rolledback {
        margin-bottom: 8px;
    }

    .listeners-hint {
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
        margin: 0 0 6px 0;
    }

    .listener-default {
        margin-left: 6px;
    }

    .listener-endpoints {
        margin-left: 6px;
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
    }

    .listener-lasterror {
        color: var(--el-color-danger);
        font-size: 0.85em;
    }

    .listener-readonly {
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
    }

    .listener-buttons {
        display: flex;
        gap: 6px;
    }

    .listener-validate-ok {
        margin-top: 8px;
        color: var(--el-color-success);
    }
</style>
