<template>
    <el-dialog :model-value="modelValue" @update:model-value="$emit('update:modelValue', $event)" :title="`Rule expression: ${targetName}`"
               width="760px" append-to-body destroy-on-close id="acl-expression-dialog" @open="load">
        <template #header="{ titleId, titleClass }"><span :id="titleId" :class="titleClass">Rule expression: {{ targetName }}</span><helplink article="access-expressions" /></template>
        <div v-loading="loading">
            <el-alert v-for="(e, i) in errors" :key="'e' + i" type="error" show-icon :closable="false" class="ae-alert" :title="e" />
            <p class="ae-hint">
                Combine rules with <b>AND</b>, <b>OR</b> and parentheses (AND binds stronger than OR). Types:
                {{ types.join(", ") }}. Example:
                <code>(RECIPIENT_EMAIL = "alice@example.com" OR SENDER_DOMAIN = example.com) AND SOURCE_IP_SUBNET = 10.0.0.0/8</code>.
                Applying the expression replaces all rules of this {{ group ? "group (they apply to every member, together with the member's own rules)" : "user" }}.
            </p>
            <el-input id="ae-text" v-model="text" type="textarea" :rows="5" spellcheck="false" placeholder="RECIPIENT_EMAIL = alice@example.com" @input="result = null" />

            <h4 class="ae-title">Test on a sample message</h4>
            <div class="ae-sample">
                <el-input id="ae-envelope-from" v-model="sample.envelopeFrom" size="small" placeholder="Envelope sender (MAIL FROM)" @input="result = null" />
                <el-input id="ae-header-from" v-model="sample.headerFrom" size="small" placeholder="From header address" @input="result = null" />
                <el-input id="ae-recipients" v-model="recipientsText" size="small" placeholder="Recipients, comma separated" @input="result = null" />
                <el-input id="ae-ip" v-model="sample.clientAddress" size="small" placeholder="Client IP" @input="result = null" />
                <el-input id="ae-port" v-model="portText" size="small" placeholder="SMTP listener port" @input="result = null" />
            </div>

            <el-alert v-if="result && !result.valid" type="error" show-icon :closable="false" class="ae-alert" id="ae-invalid"
                      :title="result.errors.map(e => `Position ${e.position}: ${e.message}`).join(' ')" />
            <el-alert v-if="result && result.valid" id="ae-valid" :type="result.matches[0] ? 'success' : 'warning'" show-icon :closable="false" class="ae-alert"
                      :title="result.matches[0] ? 'The sample message matches: the user would see it.' : 'The sample message does not match: the user would not see it.'">
                <code>{{ result.normalized }}</code>
            </el-alert>

            <div class="ae-buttons">
                <el-button id="ae-test" icon="View" :loading="testing" @click="test">Validate and test</el-button>
                <el-button id="ae-apply" type="primary" :loading="saving" @click="apply">Apply expression</el-button>
                <el-button @click="$emit('update:modelValue', false)">Close</el-button>
            </div>
        </div>
    </el-dialog>
</template>

<script lang="ts">
    import { defineComponent, PropType } from "vue";
    import { ElNotification } from "element-plus";
    import AccessRulesController, { AccessExpressionTestResult, accessRuleTypes, testAccessExpression } from "@/ApiClient/AccessRulesController";
    import { AdminUser } from "@/ApiClient/AdminUsersController";
    import { UserGroup } from "@/ApiClient/AdminUserGroupsController";
    import { getErrorMessages } from "@/ApiClient/AccountController";

    /** Text editor of access rules (AND/OR/parentheses) with a test on sample data (ADR-054). */
    export default defineComponent({
        name: "AccessExpression",
        props: {
            modelValue: { type: Boolean, required: true },
            user: { type: Object as PropType<AdminUser | null>, default: null },
            /** ADR-056: edit the rules of a user group instead of a user. */
            group: { type: Object as PropType<UserGroup | null>, default: null },
        },
        emits: ["update:modelValue", "saved"],
        data() {
            return {
                loading: false,
                testing: false,
                saving: false,
                text: "",
                version: undefined as string | undefined,
                errors: [] as string[],
                result: null as AccessExpressionTestResult | null,
                sample: { envelopeFrom: "", headerFrom: "", clientAddress: "" },
                recipientsText: "",
                portText: "",
                types: accessRuleTypes.map(t => t.type),
            };
        },
        computed: {
            targetName(): string {
                return this.group ? `group ${this.group.name}` : (this.user?.userName ?? "");
            },
        },
        methods: {
            async load() {
                if (!this.user && !this.group) return;
                this.loading = true;
                this.errors = [];
                this.result = null;
                try {
                    const api = new AccessRulesController();
                    const loaded = this.group ? await api.getGroupExpression(this.group.id) : await api.getExpression(this.user!.id);
                    this.text = loaded.expression;
                    this.version = loaded.version;
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not load the rules.");
                } finally {
                    this.loading = false;
                }
            },
            async test() {
                this.testing = true;
                this.errors = [];
                try {
                    const port = this.portText.trim() === "" ? null : Number(this.portText);
                    this.result = await testAccessExpression(this.text, [{
                        envelopeFrom: this.sample.envelopeFrom,
                        headerFrom: this.sample.headerFrom,
                        recipients: this.recipientsText.split(",").map(r => r.trim()).filter(r => r),
                        clientAddress: this.sample.clientAddress,
                        localPort: port !== null && Number.isFinite(port) ? port : null,
                    }]);
                } catch (e: any) {
                    this.result = null;
                    this.errors = getErrorMessages(e, "Could not test the expression.");
                } finally {
                    this.testing = false;
                }
            },
            async apply() {
                if (!this.user && !this.group) return;
                this.saving = true;
                this.errors = [];
                try {
                    const api = new AccessRulesController();
                    if (this.group) {
                        await api.replaceGroupFromExpression(this.group.id, this.text, this.version);
                    } else {
                        await api.replaceFromExpression(this.user!.id, this.text, this.version);
                    }
                    ElNotification.success({ title: "Saved", message: "Access rules replaced from the expression." });
                    this.$emit("saved");
                    this.$emit("update:modelValue", false);
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not save the expression.");
                } finally {
                    this.saving = false;
                }
            },
        },
    });
</script>

<style scoped>
    .ae-alert {
        margin: 8px 0;
    }

    .ae-hint {
        font-size: 0.85em;
        color: var(--el-text-color-secondary);
    }

    .ae-title {
        margin: 12px 0 6px;
    }

    .ae-sample {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 6px;
    }

    .ae-buttons {
        display: flex;
        gap: 6px;
        margin-top: 12px;
    }
</style>
