<template>
    <el-dialog :model-value="modelValue" @update:model-value="$emit('update:modelValue', $event)" :title="title" width="900px"
               append-to-body destroy-on-close id="apitokens-dialog" @open="load">
        <div v-loading="loading">
            <el-alert v-for="(e, i) in errors" :key="'e' + i" type="error" show-icon :closable="false" class="apitokens-alert apitokens-error" :title="e" />

            <p class="apitokens-hint" v-if="!userId">
                Token działa w API w Twoim imieniu (ta sama rola, uprawnienia i zakres wiadomości), w nagłówku
                <code>Authorization: Bearer &lt;token&gt;</code>. Nie daje dostępu do zarządzania kontami, regułami dostępu ani tokenami.
                Token jest pokazywany tylko raz.
            </p>
            <p class="apitokens-hint" v-else>
                Tokeny API konta <b>{{ userName }}</b>. Administrator może je unieważnić, ale nie wydaje tokenów w czyimś imieniu.
            </p>

            <el-alert v-if="created" type="success" show-icon :closable="false" class="apitokens-alert" id="apitokens-created"
                      title="Skopiuj token teraz. Po zamknięciu nie będzie można go zobaczyć ponownie.">
                <div class="apitokens-secret">
                    <el-input id="apitokens-value" :model-value="created" readonly size="small" />
                    <el-button size="small" icon="DocumentCopy" @click="copy">Copy</el-button>
                </div>
            </el-alert>

            <el-form v-if="!userId" inline @submit.prevent="create" class="apitokens-form">
                <el-form-item label="Name">
                    <el-input id="apitokens-name" v-model="name" maxlength="128" placeholder="e.g. CI pipeline" />
                </el-form-item>
                <el-form-item label="Expires in (days)">
                    <el-input-number id="apitokens-days" v-model="days" :min="1" :max="maxDays" />
                </el-form-item>
                <el-form-item>
                    <el-button id="apitokens-create" type="primary" native-type="submit" :loading="busy" :disabled="!name.trim()">Create token</el-button>
                </el-form-item>
            </el-form>

            <el-table :data="tokens" size="small" class="apitokens-table" empty-text="Brak tokenów.">
                <el-table-column prop="name" label="Name" min-width="140" />
                <el-table-column label="Token" min-width="170">
                    <template #default="scope">{{ scope.row.hint ?? scope.row.display }}</template>
                </el-table-column>
                <el-table-column label="Status" width="110">
                    <template #default="scope">
                        <span :class="['apitokens-status', 'apitokens-status-' + scope.row.status]">{{ scope.row.status }}</span>
                    </template>
                </el-table-column>
                <el-table-column label="Expires" width="170">
                    <template #default="scope">{{ formatDate(scope.row.expiresAt) }}</template>
                </el-table-column>
                <el-table-column label="Last used" width="170">
                    <template #default="scope">{{ formatDate(scope.row.lastUsedAt) }}</template>
                </el-table-column>
                <el-table-column width="110">
                    <template #default="scope">
                        <el-button v-if="scope.row.status === 'active'" size="small" type="danger" class="apitokens-revoke"
                                   @click="revoke(scope.row)">Revoke</el-button>
                    </template>
                </el-table-column>
            </el-table>
        </div>
        <template #footer>
            <el-button @click="$emit('update:modelValue', false)">Close</el-button>
        </template>
    </el-dialog>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox } from "element-plus";
    import ApiTokensController, { ApiToken, getTokenLimits } from "@/ApiClient/ApiTokensController";
    import { getErrorMessages } from "@/ApiClient/AccountController";

    /** Tokeny API (O2, ADR-042): własne (bez userId) albo konta wskazanego przez administratora. */
    export default defineComponent({
        name: "ApiTokens",
        props: {
            modelValue: { type: Boolean, required: true },
            userId: { type: String, default: null },
            userName: { type: String, default: null },
        },
        emits: ["update:modelValue"],
        data() {
            return {
                tokens: [] as ApiToken[],
                loading: false,
                busy: false,
                errors: [] as string[],
                name: "",
                days: 90,
                maxDays: 365,
                created: null as string | null,
            };
        },
        computed: {
            title(): string {
                return this.userId ? `API tokens: ${this.userName ?? ""}` : "API tokens";
            },
        },
        methods: {
            api() {
                return new ApiTokensController(this.userId);
            },
            formatDate(value: string | null): string {
                return value ? new Date(value).toLocaleString() : "—";
            },
            async load() {
                this.created = null;
                this.loading = true;
                try {
                    if (!this.userId) {
                        const limits = await getTokenLimits();
                        this.maxDays = limits.maxExpiryDays;
                        this.days = Math.min(limits.defaultExpiryDays, limits.maxExpiryDays);
                    }
                    this.tokens = await this.api().list();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Nie udało się pobrać tokenów.");
                } finally {
                    this.loading = false;
                }
            },
            async create() {
                this.busy = true;
                try {
                    const result = await this.api().create(this.name.trim(), this.days);
                    this.created = result.value;
                    this.name = "";
                    this.tokens = await this.api().list();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Nie udało się utworzyć tokenu.");
                } finally {
                    this.busy = false;
                }
            },
            async revoke(token: ApiToken) {
                try {
                    await ElMessageBox.confirm(`Unieważnić token „${token.name}”? Skrypty, które go używają, przestaną działać.`, "Revoke token",
                        { type: "warning", confirmButtonText: "Revoke" });
                } catch {
                    return;
                }
                try {
                    await this.api().revoke(token.id);
                    this.tokens = await this.api().list();
                    this.errors = [];
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Nie udało się unieważnić tokenu.");
                }
            },
            async copy() {
                if (this.created) {
                    try {
                        await navigator.clipboard.writeText(this.created);
                    } catch {
                        // Brak dostępu do schowka (np. HTTP): token można zaznaczyć ręcznie.
                    }
                }
            },
        },
    });
</script>

<style scoped>
    .apitokens-hint { margin: 0 0 12px; }
    .apitokens-alert { margin-bottom: 12px; }
    .apitokens-secret { display: flex; gap: 8px; margin-top: 6px; width: 600px; }
    .apitokens-form { margin-bottom: 8px; }
    .apitokens-status { font-weight: 600; }
    .apitokens-status-active { color: var(--el-color-success); }
    .apitokens-status-expired, .apitokens-status-revoked { color: var(--el-text-color-secondary); }
</style>
