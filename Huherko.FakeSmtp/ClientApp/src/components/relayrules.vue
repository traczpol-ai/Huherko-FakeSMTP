<template>
    <div class="relayrules vfillpanel">
        <div class="toolbar">
            <el-button id="relay-rules-add" icon="Plus" @click="addRule">Add rule</el-button>
            <el-button id="relay-rules-save" type="primary" icon="Check" :disabled="!dirty" :loading="saving" @click="save">Save rules</el-button>
            <el-button id="relay-rules-reload" icon="Refresh" :loading="loading" @click="reload">Reload</el-button>
            <span v-if="dirty" class="relay-dirty" id="relay-rules-dirty">Unsaved changes</span>
        </div>

        <div class="relay-body" v-loading="loading">
            <el-alert v-if="error" type="error" show-icon :title="error" class="relay-alert" id="relay-rules-error" @close="error = ''" />

            <template v-if="view">
                <el-alert id="relay-rules-state" :type="stateType" :closable="false" show-icon class="relay-alert" :title="stateTitle">
                    {{ stateText }}
                </el-alert>
                <el-alert v-if="view.legacyAutoRelaySettingsIgnored" type="warning" :closable="false" show-icon class="relay-alert"
                          id="relay-rules-legacy"
                          title="Old auto-relay settings (Auto-Relay Recipients / auto relay expression) are set but ignored. Add equivalent rules here." />

                <p class="relay-help">
                    Rules are checked from top to bottom for each recipient. The first enabled rule whose conditions all match decides
                    (conditions of the same type: any value; different types: all must match). If no rule matches, the message does not leave
                    Huherko FakeSMTP. Automatic rules apply to messages received over SMTP; manual rules allow administrators to Relay, Reply and
                    Compose to the given recipients.
                </p>

                <el-empty v-if="rules.length === 0" id="relay-rules-empty" description="No relay rules. Nothing is sent outside, even when relay is enabled." />

                <el-card v-for="(rule, index) in rules" :key="rule.key" class="relay-rule" :class="{ 'relay-rule-disabled': !rule.isEnabled }"
                         shadow="never" :id="`relay-rule-${index}`">
                    <div class="relay-rule-header">
                        <span class="relay-rule-index">#{{ index + 1 }}</span>
                        <el-switch v-model="rule.isEnabled" :id="`relay-rule-enabled-${index}`" title="Enabled" @change="touch" />
                        <div class="relay-field relay-name">
                            <el-input v-model="rule.name" :id="`relay-rule-name-${index}`" placeholder="Rule name" maxlength="100" @input="touch" />
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].name`)" :key="m">{{ m }}</div>
                        </div>
                        <div class="relay-field">
                            <el-select v-model="rule.action" :id="`relay-rule-action-${index}`" style="width: 230px" @change="touch">
                                <el-option v-for="a in actions" :key="a.value" :label="a.label" :value="a.value" />
                            </el-select>
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].action`)" :key="m">{{ m }}</div>
                        </div>
                        <div class="relay-field">
                            <el-select v-model="rule.scope" :id="`relay-rule-scope-${index}`" style="width: 280px" @change="touch">
                                <el-option v-for="s in scopes" :key="s.value" :label="s.label" :value="s.value" />
                            </el-select>
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].scope`)" :key="m">{{ m }}</div>
                        </div>
                        <span class="relay-rule-buttons">
                            <el-button size="small" icon="ArrowUp" :disabled="index === 0" title="Move up" @click="move(index, -1)" />
                            <el-button size="small" icon="ArrowDown" :disabled="index === rules.length - 1" title="Move down" @click="move(index, 1)" />
                            <el-button size="small" type="danger" icon="Delete" title="Remove rule" :id="`relay-rule-remove-${index}`" @click="removeRule(index)" />
                        </span>
                    </div>

                    <div v-if="rule.action === 'REDIRECT'" class="relay-field relay-redirect">
                        <el-input v-model="rule.redirectText" :id="`relay-rule-redirect-${index}`" @input="touch"
                                  placeholder="Redirect to (comma separated), e.g. qa@team.example">
                            <template #prepend>Redirect to</template>
                        </el-input>
                        <div class="relay-error" v-for="m in redirectErrors(index)" :key="m">{{ m }}</div>
                    </div>

                    <div v-if="rule.action !== 'BLOCK'" class="relay-target">
                        <div class="relay-field relay-target-host">
                            <el-input v-model="rule.targetHost" :id="`relay-rule-host-${index}`" @input="touch"
                                      placeholder="IP address or DNS name, e.g. smtp.example.com">
                                <template #prepend>Send via server</template>
                            </el-input>
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].targetHost`)" :key="m">{{ m }}</div>
                        </div>
                        <div class="relay-field">
                            <el-input-number v-model="rule.targetPort" :id="`relay-rule-port-${index}`" :min="1" :max="65535" controls-position="right"
                                             :disabled="!rule.targetHost" placeholder="25" style="width: 130px" @change="touch" />
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].targetPort`)" :key="m">{{ m }}</div>
                        </div>
                        <div class="relay-field">
                            <el-select v-model="rule.targetTlsMode" :id="`relay-rule-tls-${index}`" :disabled="!rule.targetHost" style="width: 200px" @change="touch">
                                <el-option v-for="t in tlsModes" :key="t.value" :label="t.label" :value="t.value" />
                            </el-select>
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].targetTlsMode`)" :key="m">{{ m }}</div>
                        </div>
                    </div>
                    <div v-if="rule.action !== 'BLOCK'" class="relay-target">
                        <div class="relay-field">
                            <el-input v-model="rule.targetLogin" :id="`relay-rule-login-${index}`" autocomplete="off" placeholder="empty = no authentication" style="width: 260px" @input="touch">
                                <template #prepend>Login</template>
                            </el-input>
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].targetLogin`)" :key="m">{{ m }}</div>
                        </div>
                        <div class="relay-field">
                            <el-input v-model="rule.targetPassword" type="password" show-password :id="`relay-rule-password-${index}`" autocomplete="new-password"
                                      :placeholder="rule.hasTargetPassword ? 'Leave blank to keep current password' : 'Password'" style="width: 300px" @input="touch">
                                <template #prepend>Password</template>
                            </el-input>
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].targetPassword`)" :key="m">{{ m }}</div>
                        </div>
                        <div class="relay-field">
                            <el-input v-model="rule.senderAddress" :id="`relay-rule-sender-${index}`" placeholder="empty = original sender" style="width: 360px" @input="touch">
                                <template #prepend>Sender address</template>
                            </el-input>
                            <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].senderAddress`)" :key="m">{{ m }}</div>
                        </div>
                    </div>

                    <div class="relay-conditions">
                        <el-input v-model="rule.expression" type="textarea" :rows="2" :id="`relay-rule-expression-${index}`" @input="touch"
                                  placeholder="e.g. SENDER_DOMAIN = example.com AND (SOURCE_IP = 10.0.0.5 OR RECIPIENT_DOMAIN IN partners)" />
                        <div class="relay-hint">
                            Fields: {{ fieldList }}. Operators AND, OR and parentheses; <code>FIELD IN group</code> (or <code>FIELD = $group</code>) uses an object group
                            (email, domain or IP) from Access rules &gt; Object groups.
                        </div>
                        <div class="relay-error" v-for="m in fieldErrors(`rules[${index}].expression`).concat(fieldErrors(`rules[${index}].conditions`))" :key="m">{{ m }}</div>
                        <div class="relay-warning" v-for="m in rule.warnings" :key="m">{{ m }}</div>
                    </div>
                </el-card>

                <el-collapse class="relay-test" v-model="testOpen">
                    <el-collapse-item title="Test rules (uses the rules shown above, including unsaved changes; nothing is sent)" name="test">
                        <el-form label-width="190px" @submit.prevent>
                            <el-form-item label="Mode">
                                <el-radio-group v-model="test.mode" id="relay-test-mode">
                                    <el-radio-button value="AUTOMATIC">Received over SMTP</el-radio-button>
                                    <el-radio-button value="MANUAL">Manual (Relay / Reply / Compose)</el-radio-button>
                                </el-radio-group>
                            </el-form-item>
                            <el-form-item label="Sender">
                                <el-input v-model="test.sender" id="relay-test-sender" placeholder="sender@example.com" />
                            </el-form-item>
                            <el-form-item label="Recipients">
                                <el-input v-model="test.recipients" id="relay-test-recipients" placeholder="a@example.com, b@example.com" />
                            </el-form-item>
                            <el-form-item label="Sending server IP">
                                <el-input v-model="test.clientIp" id="relay-test-ip" placeholder="192.0.2.10" />
                            </el-form-item>
                            <el-form-item label="Sending server name (EHLO)">
                                <el-input v-model="test.clientName" id="relay-test-host" placeholder="mail.example.com" />
                            </el-form-item>
                            <el-form-item label="Received headers">
                                <el-input v-model="test.receivedHeaders" id="relay-test-received" type="textarea" :rows="3"
                                          placeholder="Received: from mx.partner.example (mx.partner.example [198.51.100.7]) by gw.example; ..." />
                            </el-form-item>
                            <el-form-item>
                                <el-button id="relay-test-run" :loading="testing" @click="runTest">Test</el-button>
                            </el-form-item>
                        </el-form>
                        <div class="relay-error" v-for="(msgs, key) in testErrors" :key="key">{{ key }}: {{ msgs.join(" ") }}</div>
                        <el-table v-if="testResult" :data="testResult.decisions" size="small" id="relay-test-result" border>
                            <el-table-column prop="recipient" label="Recipient" />
                            <el-table-column label="Rule">
                                <template #default="scope">
                                    {{ scope.row.ruleIndex !== null ? `#${scope.row.ruleIndex + 1} ${scope.row.ruleName}` : "— (no rule matches)" }}
                                </template>
                            </el-table-column>
                            <el-table-column label="Server">
                                <template #default="scope">
                                    {{ scope.row.targets.length ? (scope.row.server || "no server in the rule!") : "—" }}
                                </template>
                            </el-table-column>
                            <el-table-column label="Result">
                                <template #default="scope">
                                    <span :class="scope.row.targets.length ? 'relay-allowed' : 'relay-blocked'">{{ describeDecision(scope.row) }}</span>
                                </template>
                            </el-table-column>
                        </el-table>
                    </el-collapse-item>
                </el-collapse>
            </template>
        </div>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox, ElNotification } from "element-plus";
    import RelayRulesController, {
        RelayRule, RelayRulesView, RelayRuleConditionType, RelayRuleTestView, RelayRuleTestDecision,
    } from "@/ApiClient/RelayRulesController";

    interface EditableRule extends RelayRule {
        key: number;
        redirectText: string;
    }

    let nextKey = 1;

    const conditionTypes: { value: RelayRuleConditionType, label: string, placeholder: string }[] = [
        { value: "SENDER_EMAIL", label: "Sender address", placeholder: "sender@example.com (envelope or From header)" },
        { value: "SENDER_DOMAIN", label: "Sender domain", placeholder: "example.com or *.example.com" },
        { value: "RECIPIENT_EMAIL", label: "Recipient address", placeholder: "recipient@example.com" },
        { value: "RECIPIENT_DOMAIN", label: "Recipient domain", placeholder: "example.com or *.example.com" },
        { value: "SOURCE_IP", label: "Sending server IP", placeholder: "192.0.2.10 or 10.0.0.0/8" },
        { value: "SOURCE_HOST", label: "Sending server name (EHLO)", placeholder: "mail.example.com or *.example.com" },
        { value: "RELAY_HOST", label: "Intermediate server name (Received)", placeholder: "mx.example.com or *.example.com" },
        { value: "RELAY_IP", label: "Intermediate server IP (Received)", placeholder: "198.51.100.7 or 198.51.100.0/24" },
    ];

    /** Reguły relay (ADR-048): co i dokąd może wyjść na zewnątrz. Widoczne wyłącznie dla roli Administrator. */
    export default defineComponent({
        name: "RelayRulesPanel",
        data() {
            return {
                view: null as RelayRulesView | null,
                rules: [] as EditableRule[],
                dirty: false,
                loading: false,
                saving: false,
                error: "",
                errors: {} as Record<string, string[]>,
                testOpen: [] as string[],
                testing: false,
                testErrors: {} as Record<string, string[]>,
                testResult: null as RelayRuleTestView | null,
                test: { mode: "AUTOMATIC" as "AUTOMATIC" | "MANUAL", sender: "", recipients: "", clientIp: "", clientName: "", receivedHeaders: "" },
                conditionTypes,
                actions: [
                    { value: "FORWARD", label: "Forward to the recipient" },
                    { value: "REDIRECT", label: "Redirect to other addresses" },
                    { value: "BLOCK", label: "Block (do not send)" },
                ],
                tlsModes: [
                    { value: "Auto", label: "TLS: Auto" },
                    { value: "StartTls", label: "TLS: STARTTLS" },
                    { value: "StartTlsWhenAvailable", label: "TLS: STARTTLS if available" },
                    { value: "SslOnConnect", label: "TLS: on connect" },
                    { value: "None", label: "TLS: None" },
                ],
                scopes: [
                    { value: "AUTOMATIC", label: "Automatic (received over SMTP)" },
                    { value: "MANUAL", label: "Manual (Relay / Reply / Compose)" },
                    { value: "BOTH", label: "Automatic and manual" },
                ],
            };
        },
        computed: {
            fieldList(): string {
                return conditionTypes.map(t => t.value).join(", ");
            },
            stateType(): string {
                if (!this.view?.relayEnabled) return "info";
                return this.view.rules.some(r => r.isEnabled) ? "error" : "success";
            },
            stateTitle(): string {
                if (!this.view?.relayEnabled) return "External relay: OFF";
                return this.view.rules.some(r => r.isEnabled) ? "External relay: ON, saved rules apply" : "External relay: ON, but no rules: nothing leaves";
            },
            stateText(): string {
                if (!this.view?.relayEnabled) {
                    return "Nothing leaves Huherko FakeSMTP. Rules take effect after an administrator allows external relay in Settings > Message Relay.";
                }
                return "Only messages matching the saved rules below are sent, through the server set in the matching rule.";
            },
        },
        async mounted() {
            await this.reload();
        },
        methods: {
            toEditable(rule: RelayRule): EditableRule {
                return {
                    ...rule,
                    conditions: [],
                    expression: rule.expression ?? "",
                    warnings: rule.warnings ?? [],
                    redirectTo: [...(rule.redirectTo ?? [])],
                    targetHost: rule.targetHost ?? "",
                    targetLogin: rule.targetLogin ?? "",
                    targetPassword: "",
                    senderAddress: rule.senderAddress ?? "",
                    targetPort: rule.targetPort ?? 25,
                    targetTlsMode: rule.targetTlsMode ?? "Auto",
                    redirectText: (rule.redirectTo ?? []).join(", "),
                    key: nextKey++,
                };
            },
            toRules(): RelayRule[] {
                return this.rules.map(r => ({
                    id: r.id,
                    name: r.name,
                    isEnabled: r.isEnabled,
                    action: r.action,
                    scope: r.scope,
                    redirectTo: r.redirectText.split(",").map(a => a.trim()).filter(a => a !== ""),
                    targetHost: r.targetHost,
                    targetPort: r.targetPort ?? 25,
                    targetTlsMode: r.targetTlsMode ?? "Auto",
                    targetLogin: r.targetLogin,
                    targetPassword: r.targetPassword,
                    senderAddress: r.senderAddress,
                    conditions: [],
                    expression: r.expression,
                }));
            },
            async reload() {
                if (this.dirty) {
                    try {
                        await ElMessageBox.confirm("Discard unsaved changes?", "Reload rules", { confirmButtonText: "Discard", cancelButtonText: "Cancel", type: "warning" });
                    } catch {
                        return;
                    }
                }

                this.loading = true;
                this.error = "";
                try {
                    this.apply(await new RelayRulesController().get());
                } catch (e: any) {
                    this.error = e?.response?.data?.title || e?.message || "Could not load relay rules.";
                } finally {
                    this.loading = false;
                }
            },
            apply(view: RelayRulesView) {
                this.view = view;
                this.rules = view.rules.map(r => this.toEditable(r));
                this.errors = {};
                this.dirty = false;
            },
            touch() {
                this.dirty = true;
            },
            addRule() {
                this.rules.push(this.toEditable({
                    name: `Rule ${this.rules.length + 1}`,
                    isEnabled: true,
                    action: "FORWARD",
                    scope: "AUTOMATIC",
                    redirectTo: [],
                    targetHost: "",
                    targetPort: 25,
                    targetTlsMode: "Auto",
                    targetLogin: "",
                    targetPassword: "",
                    senderAddress: "",
                    conditions: [],
                    expression: "RECIPIENT_DOMAIN = ",
                }));
                this.touch();
            },
            removeRule(index: number) {
                this.rules.splice(index, 1);
                this.errors = {};
                this.touch();
            },
            move(index: number, delta: number) {
                const [rule] = this.rules.splice(index, 1);
                this.rules.splice(index + delta, 0, rule);
                this.errors = {};
                this.touch();
            },
            placeholder(type: RelayRuleConditionType): string {
                return conditionTypes.find(t => t.value === type)?.placeholder ?? "";
            },
            /** Banner text: the title plus every concrete reason ("Rule 2 (name), expression: ... (position 5)"). */
            describeProblem(problem: any): string {
                const title = problem?.title || "Invalid relay rules.";
                const reasons: string[] = [];
                for (const [key, messages] of Object.entries<string[]>(problem?.errors ?? {})) {
                    const m = /^rules\[(\d+)\]\.?(.*)$/.exec(key);
                    let where = key;
                    if (m) {
                        const index = Number(m[1]);
                        const name = this.rules[index]?.name;
                        where = `Rule ${index + 1}${name ? ` "${name}"` : ""}${m[2] ? `, ${m[2].replace(/\[\d+\]/g, "")}` : ""}`;
                    }
                    reasons.push(`${where}: ${(messages ?? []).join(" ")}`);
                }
                return reasons.length ? `${title} ${reasons.join(" | ")}` : title;
            },
            fieldErrors(key: string): string[] {
                return this.errors[key] ?? [];
            },
            redirectErrors(index: number): string[] {
                const prefix = `rules[${index}].redirectTo`;
                return Object.keys(this.errors).filter(k => k.startsWith(prefix)).flatMap(k => this.errors[k]);
            },
            async save() {
                if (!this.view) return;
                if (this.view.relayEnabled && this.rules.some(r => r.isEnabled && r.action !== "BLOCK")) {
                    try {
                        await ElMessageBox.confirm(
                            "External relay is ON. After saving, messages matching these rules will be sent outside Huherko FakeSMTP. Continue?",
                            "Save relay rules", { confirmButtonText: "Save", cancelButtonText: "Cancel", type: "warning" });
                    } catch {
                        return;
                    }
                }

                this.saving = true;
                this.error = "";
                try {
                    const result = await new RelayRulesController().replace(this.toRules(), this.view.version);
                    if (result.ok) {
                        this.apply(result.view);
                        ElNotification.success({ title: "Relay rules saved", message: `${result.view.rules.length} rule(s)` });
                    } else {
                        this.errors = result.problem.errors ?? {};
                        this.error = result.problem.status === 409
                            ? "Relay rules were changed by someone else. Reload them and apply your changes again."
                            : this.describeProblem(result.problem);
                    }
                } catch (e: any) {
                    this.error = e?.response?.data?.title || e?.message || "Could not save relay rules.";
                } finally {
                    this.saving = false;
                }
            },
            async runTest() {
                this.testing = true;
                this.testErrors = {};
                this.testResult = null;
                try {
                    const result = await new RelayRulesController().test({
                        mode: this.test.mode,
                        sender: this.test.sender,
                        recipients: this.test.recipients.split(",").map(a => a.trim()).filter(a => a !== ""),
                        clientIp: this.test.clientIp,
                        clientName: this.test.clientName,
                        receivedHeaders: this.test.receivedHeaders,
                        rules: this.toRules(),
                    });
                    if (result.ok) {
                        this.testResult = result.result;
                    } else {
                        this.testErrors = Object.keys(result.problem.errors ?? {}).length
                            ? result.problem.errors
                            : { error: [result.problem.title] };
                    }
                } catch (e: any) {
                    this.testErrors = { error: [e?.message || "Test failed."] };
                } finally {
                    this.testing = false;
                }
            },
            describeDecision(d: RelayRuleTestDecision): string {
                switch (d.action) {
                    case "FORWARD": return d.targets.length ? `Sent to ${d.targets.join(", ")}` : "Not sent (invalid recipient)";
                    case "REDIRECT": return `Redirected to ${d.targets.join(", ")}`;
                    case "BLOCK": return "Blocked by rule";
                    default: return "Not sent (no rule matches)";
                }
            },
        },
    });
</script>

<style scoped>
    .relayrules {
        display: flex;
        flex-direction: column;
    }

    .relay-body {
        flex: 1 1 auto;
        overflow: auto;
        padding: 8px 0;
    }

    .relay-alert {
        margin-bottom: 8px;
    }

    .relay-help {
        font-size: 13px;
        color: var(--el-text-color-secondary);
        max-width: 1100px;
    }

    .relay-dirty {
        margin-left: 12px;
        color: var(--el-color-warning);
        font-size: 13px;
    }

    .relay-rule {
        margin-bottom: 10px;
    }

    .relay-rule-disabled {
        opacity: 0.6;
    }

    .relay-rule-header, .relay-condition {
        display: flex;
        align-items: flex-start;
        gap: 8px;
        flex-wrap: wrap;
        margin-bottom: 6px;
    }

    .relay-rule-index {
        font-weight: bold;
        line-height: 32px;
        min-width: 30px;
    }

    .relay-name {
        flex: 1 1 200px;
    }

    .relay-value {
        flex: 1 1 300px;
    }

    .relay-rule-buttons {
        margin-left: auto;
    }

    .relay-redirect {
        margin: 0 0 8px 38px;
    }

    .relay-target {
        display: flex;
        gap: 8px;
        flex-wrap: wrap;
        align-items: flex-start;
        margin: 0 0 8px 38px;
    }

    .relay-target-host {
        flex: 1 1 360px;
    }

    .relay-hint {
        color: var(--el-text-color-secondary);
        font-size: 12px;
        margin-top: 4px;
    }

    .relay-warning {
        color: var(--el-color-warning);
        font-size: 12px;
        margin-top: 4px;
    }

    .relay-conditions {
        margin-left: 38px;
    }

    .relay-error {
        color: var(--el-color-danger);
        font-size: 12px;
    }

    .relay-test {
        margin-top: 16px;
        max-width: 1100px;
    }

    .relay-allowed {
        color: var(--el-color-danger);
        font-weight: bold;
    }

    .relay-blocked {
        color: var(--el-color-success);
    }
</style>
