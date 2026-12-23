<template>
    <el-dialog :model-value="modelValue" @update:model-value="$emit('update:modelValue', $event)" :title="title" width="820px"
               append-to-body destroy-on-close class="acl-dialog" id="acl-dialog" @open="load">
        <template #header="{ titleId, titleClass }"><span :id="titleId" :class="titleClass">{{ title }}</span><helplink article="access-rules" /></template>
        <div v-loading="loading">
            <el-alert v-for="(e, i) in errors" :key="'e' + i" type="error" show-icon :closable="false" class="acl-alert acl-error" :title="e" />
            <el-alert v-if="conflict" type="warning" show-icon :closable="false" class="acl-alert"
                      title="Another administrator changed the rules in the meantime.">
                <el-button size="small" @click="load">Reload</el-button>
            </el-alert>

            <template v-if="rules">
                <el-alert v-if="!rules.rulesApply" type="info" show-icon :closable="false" class="acl-alert"
                          title="An administrator sees all messages; rules apply only to the User role." />
                <el-alert v-if="!rules.isEnabled" type="warning" show-icon :closable="false" class="acl-alert"
                          title="The account is disabled: the user sees no messages regardless of the rules." />
                <p class="acl-hint">
                    A user sees a message when it matches <b>at least one</b> enabled rule (OR). No rules = no access.
                    Matching is exact and case-insensitive; no wildcards. A change takes effect from the next request in Web, IMAP and POP3.
                </p>

                <template v-if="rules.isSimple">
                    <el-table :data="rows" class="acl-rules-table" empty-text="No rules: the user sees no messages." size="small">
                        <el-table-column label="Type" width="300">
                            <template #default="scope">
                                <el-select v-model="scope.row.type" class="acl-rule-type" size="small" @change="dirty">
                                    <el-option v-for="t in types" :key="t.type" :value="t.type" :label="t.label" />
                                </el-select>
                            </template>
                        </el-table-column>
                        <el-table-column label="Value" min-width="260">
                            <template #default="scope">
                                <el-input v-model="scope.row.value" class="acl-rule-value" size="small" :placeholder="placeholder(scope.row.type)"
                                          @input="dirty" />
                                <el-select v-if="scope.row.type === 'SMTP_LISTENER' && smtpListeners.length" size="small" class="acl-listener-pick"
                                           placeholder="Pick a listener" :model-value="null"
                                           @change="(v: string) => { scope.row.value = v; dirty(); }">
                                    <el-option v-for="l in smtpListeners" :key="l.value" :value="l.value" :label="l.label" />
                                </el-select>
                                <div v-if="fieldError(scope.$index)" class="acl-rule-error">{{ fieldError(scope.$index) }}</div>
                            </template>
                        </el-table-column>
                        <el-table-column label="Enabled" width="80">
                            <template #default="scope">
                                <el-switch v-model="scope.row.isEnabled" class="acl-rule-enabled" size="small" @change="dirty" />
                            </template>
                        </el-table-column>
                        <el-table-column width="60">
                            <template #default="scope">
                                <el-button size="small" type="danger" link icon="Delete" class="acl-rule-remove" title="Remove rule"
                                           @click="removeRow(scope.$index)" />
                            </template>
                        </el-table-column>
                    </el-table>
                    <el-button id="acl-add" size="small" icon="Plus" class="acl-add" @click="addRow">Add rule</el-button>
                </template>
                <template v-else>
                    <el-alert type="warning" show-icon :closable="false" class="acl-alert"
                              title="This user's rules use AND or nested groups. The editor shows them read-only; change them through the API (PUT api/admin/users/{id}/access-rules)." />
                    <ul class="acl-tree">
                        <li v-for="(line, i) in treeLines" :key="i" :style="{ paddingLeft: line.depth * 18 + 'px' }" :class="{ 'acl-off': !line.enabled }">
                            {{ line.text }}
                        </li>
                    </ul>
                </template>

                <div class="acl-buttons">
                    <el-button id="acl-preview" icon="View" @click="preview" :loading="previewing">
                        {{ rules.isSimple ? "Preview what the user sees" : "Show what the user sees" }}
                    </el-button>
                    <el-button id="acl-save" type="primary" @click="save" :loading="saving" :disabled="!rules.isSimple">Save rules</el-button>
                    <el-button id="acl-expression" @click="expressionVisible = true">Expression editor</el-button>
                    <el-button @click="$emit('update:modelValue', false)">Close</el-button>
                </div>
                <access-expression v-model="expressionVisible" :user="user" @saved="onExpressionSaved" />

                <div v-if="previewResult" id="acl-preview-result" class="acl-preview">
                    <div class="acl-preview-summary">
                        <span v-if="previewResult.access === 'All'">Administrator: sees all messages (<b id="acl-preview-total">{{ previewResult.total }}</b>).</span>
                        <span v-else>
                            {{ previewIsDraft ? "With the rules from the form (unsaved) the user would see" : "The user sees" }}
                            <b id="acl-preview-total">{{ previewResult.total }}</b> messages ({{ previewResult.unread }} unread)<span v-if="previewResult.mailboxes.length">
                                in mailboxes: {{ previewResult.mailboxes.map(m => `${m.name} (${m.total})`).join(", ") }}</span>.
                        </span>
                    </div>
                    <el-table v-if="previewResult.recent.length" :data="previewResult.recent" size="small" class="acl-preview-table">
                        <el-table-column label="Received" width="160">
                            <template #default="scope">{{ formatDate(scope.row.receivedDate) }}</template>
                        </el-table-column>
                        <el-table-column prop="from" label="From" min-width="160" show-overflow-tooltip />
                        <el-table-column prop="deliveredTo" label="Delivered to" min-width="160" show-overflow-tooltip />
                        <el-table-column prop="subject" label="Subject" min-width="180" show-overflow-tooltip />
                        <el-table-column prop="mailbox" label="Mailbox" width="100" />
                    </el-table>
                    <p v-if="previewResult.total > previewResult.recent.length" class="acl-hint">Pokazano {{ previewResult.recent.length }} najnowszych.</p>
                </div>
            </template>
        </div>
    </el-dialog>
</template>

<script lang="ts">
    import { defineComponent, PropType } from "vue";
    import { ElNotification } from "element-plus";
    import AccessRulesController, { AccessPreview, AccessRuleGroup, AccessRules, accessRuleTypes, getFieldErrors } from "@/ApiClient/AccessRulesController";
    import { AdminUser } from "@/ApiClient/AdminUsersController";
    import ListenersController, { listenerRuleValue } from "@/ApiClient/ListenersController";
    import AccessExpression from "@/components/accessexpression.vue";

    interface Row { type: string; value: string; isEnabled: boolean }

    /** Edytor reguł ACL użytkownika i podgląd „co widzi użytkownik” (etap 10a, ADR-027). */
    export default defineComponent({
        name: "UserAccessRules",
        components: { AccessExpression },
        props: {
            modelValue: { type: Boolean, required: true },
            user: { type: Object as PropType<AdminUser | null>, default: null },
        },
        emits: ["update:modelValue", "saved"],
        data() {
            return {
                expressionVisible: false,
                loading: false,
                saving: false,
                previewing: false,
                rules: null as AccessRules | null,
                rows: [] as Row[],
                errors: [] as string[],
                fieldErrors: {} as Record<string, string>,
                conflict: false,
                previewResult: null as AccessPreview | null,
                previewIsDraft: false,
                types: accessRuleTypes,
                smtpListeners: [] as { value: string; label: string }[],
            };
        },
        computed: {
            title(): string {
                return `Access rules: ${this.user?.userName ?? ""}`;
            },
            treeLines(): { depth: number; text: string; enabled: boolean }[] {
                const lines: { depth: number; text: string; enabled: boolean }[] = [];
                const walk = (groups: AccessRuleGroup[], depth: number, parentEnabled: boolean) => {
                    for (const g of groups) {
                        const enabled = parentEnabled && g.isEnabled;
                        lines.push({ depth, text: `Group ${g.operator}${g.isEnabled ? "" : " (disabled)"}`, enabled });
                        for (const r of g.rules) {
                            lines.push({ depth: depth + 1, text: `${r.type} = ${r.value}${r.isEnabled ? "" : " (disabled)"}`, enabled: enabled && r.isEnabled });
                        }
                        walk(g.groups, depth + 1, enabled);
                    }
                };
                walk(this.rules?.groups ?? [], 0, true);
                return lines;
            },
        },
        methods: {
            async onExpressionSaved() {
                await this.load();
                this.$emit("saved");
            },
            api() {
                return new AccessRulesController();
            },
            placeholder(type: string): string {
                return this.types.find(t => t.type === type)?.placeholder ?? "";
            },
            formatDate(value: string): string {
                return value ? new Date(value).toLocaleString() : "";
            },
            fieldError(index: number): string | null {
                const prefix = `rules[${index}]`;
                const key = Object.keys(this.fieldErrors).find(k => k === `${prefix}.value` || k === `${prefix}.type` || k === prefix);
                return key ? this.fieldErrors[key] : null;
            },
            dirty() {
                this.fieldErrors = {};
                if (this.previewIsDraft) {
                    this.previewResult = null;
                }
            },
            addRow() {
                this.rows.push({ type: "RECIPIENT_EMAIL", value: "", isEnabled: true });
                this.dirty();
            },
            removeRow(index: number) {
                this.rows.splice(index, 1);
                this.dirty();
                this.previewResult = null;
            },
            input() {
                return {
                    expectedVersion: this.rules?.version,
                    rules: this.rows.map(r => ({ type: r.type, value: r.value, isEnabled: r.isEnabled })),
                };
            },
            async loadListeners() {
                // Etap 11b: podpowiedź wartości SMTP_LISTENER z listy listenerów SMTP (brak listy nie blokuje edycji).
                try {
                    const listeners = await new ListenersController().list();
                    this.smtpListeners = listeners
                        .filter(l => l.protocol === "SMTP")
                        .map(l => ({ value: listenerRuleValue(l), label: l.name }))
                        .filter(x => !!x.value)
                        .map(x => ({ value: x.value as string, label: `${x.label} (${x.value})` }));
                } catch {
                    this.smtpListeners = [];
                }
            },
            async load() {
                if (!this.user) {
                    return;
                }
                this.loadListeners();
                this.loading = true;
                this.errors = [];
                this.fieldErrors = {};
                this.conflict = false;
                this.previewResult = null;
                try {
                    this.rules = await this.api().get(this.user.id);
                    const group = this.rules.groups[0];
                    this.rows = this.rules.isSimple && group
                        ? group.rules.map(r => ({ type: r.type, value: r.value, isEnabled: r.isEnabled }))
                        : [];
                } catch (e: any) {
                    this.errors = getFieldErrors(e, "Failed to load the rules.").general;
                } finally {
                    this.loading = false;
                }
            },
            async preview() {
                if (!this.user || !this.rules) {
                    return;
                }
                this.previewing = true;
                this.errors = [];
                this.fieldErrors = {};
                try {
                    this.previewIsDraft = this.rules.isSimple;
                    this.previewResult = await this.api().preview(this.user.id, this.rules.isSimple ? this.input() : undefined);
                } catch (e: any) {
                    const parsed = getFieldErrors(e, "Failed to calculate the preview.");
                    this.fieldErrors = parsed.fields;
                    this.errors = parsed.general;
                    this.previewResult = null;
                } finally {
                    this.previewing = false;
                }
            },
            async save() {
                if (!this.user || !this.rules) {
                    return;
                }
                this.saving = true;
                this.errors = [];
                this.fieldErrors = {};
                this.conflict = false;
                try {
                    this.rules = await this.api().replace(this.user.id, this.input());
                    const group = this.rules.groups[0];
                    this.rows = group ? group.rules.map(r => ({ type: r.type, value: r.value, isEnabled: r.isEnabled })) : [];
                    ElNotification.success({ title: "Saved", message: "Rules saved; they apply from the user's next request." });
                    this.$emit("saved");
                    this.previewIsDraft = false;
                    this.previewResult = await this.api().preview(this.user.id);
                } catch (e: any) {
                    if (e?.response?.status === 409) {
                        this.conflict = true;
                    } else {
                        const parsed = getFieldErrors(e, "Failed to save the rules.");
                        this.fieldErrors = parsed.fields;
                        this.errors = parsed.general;
                    }
                } finally {
                    this.saving = false;
                }
            },
        },
    });
</script>

<style scoped>
    .acl-alert {
        margin-bottom: 8px;
    }

    .acl-hint {
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
        margin: 4px 0 8px;
    }

    .acl-rule-error {
        color: var(--el-color-danger);
        font-size: 0.85em;
        margin-top: 2px;
    }

    .acl-add {
        margin-top: 6px;
    }

    .acl-buttons {
        display: flex;
        gap: 6px;
        margin-top: 12px;
    }

    .acl-preview {
        margin-top: 12px;
        border-top: 1px solid var(--el-border-color);
        padding-top: 8px;
    }

    .acl-preview-summary {
        margin-bottom: 6px;
    }

    .acl-tree {
        list-style: none;
        padding: 0;
        font-family: monospace;
    }

    .acl-off {
        color: var(--el-text-color-disabled);
        text-decoration: line-through;
    }
</style>
