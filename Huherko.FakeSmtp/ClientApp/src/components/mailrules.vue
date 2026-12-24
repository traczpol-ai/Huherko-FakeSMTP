<template>
    <el-dialog v-model="visible" title="Mail rules" width="860px" append-to-body align-center destroy-on-close @closed="$emit('closed')">
        <template #header="{ titleId, titleClass }"><span :id="titleId" :class="titleClass">Mail rules</span><helplink article="mail-rules" /></template>
        <div class="mailrules">
            <p class="hint">
                Rules are yours alone and only change how you see your mail: folder, read state, importance, category or
                removal from your mailbox. They never change the message or what other users see. Lower priority numbers run first.
            </p>
            <el-alert v-if="error" type="error" :title="error" show-icon :closable="false" />

            <template v-if="!editing">
                <el-table :data="rules" size="small" empty-text="No rules yet" class="rules-table">
                    <el-table-column label="On" width="60">
                        <template #default="{ row }">
                            <el-switch :model-value="row.isEnabled" size="small" @change="(v: boolean) => toggle(row, v)" />
                        </template>
                    </el-table-column>
                    <el-table-column prop="priority" label="#" width="50" />
                    <el-table-column prop="name" label="Name" min-width="140" />
                    <el-table-column label="When" min-width="200">
                        <template #default="{ row }">{{ describeConditions(row) }}</template>
                    </el-table-column>
                    <el-table-column label="Then" min-width="200">
                        <template #default="{ row }">
                            {{ describeActions(row) }}
                            <el-tag v-if="row.stopProcessing" size="small" type="info">stop</el-tag>
                            <el-tooltip v-if="row.warnings.length" :content="row.warnings.join(' ')"><el-icon style="color: orange"><Warning /></el-icon></el-tooltip>
                        </template>
                    </el-table-column>
                    <el-table-column width="230">
                        <template #default="{ row }">
                            <el-button size="small" icon="Edit" title="Edit" @click="edit(row)" />
                            <el-button size="small" icon="VideoPlay" title="Run on existing messages" @click="run(row)" />
                            <el-button size="small" icon="Top" title="Higher priority" @click="move(row, -1)" />
                            <el-button size="small" icon="Bottom" title="Lower priority" @click="move(row, 1)" />
                            <el-button size="small" icon="Delete" title="Delete" @click="remove(row)" />
                        </template>
                    </el-table-column>
                </el-table>
                <el-button class="new-rule" icon="Plus" @click="create()">New rule</el-button>
            </template>

            <el-form v-else :model="form" label-position="top" size="small" @submit.prevent>
                <el-form-item label="Name">
                    <el-input v-model="form.name" maxlength="100" name="ruleName" />
                </el-form-item>
                <el-form-item label="When a message matches">
                    <el-radio-group v-model="form.matchAll">
                        <el-radio :value="true">all conditions</el-radio>
                        <el-radio :value="false">any condition</el-radio>
                    </el-radio-group>
                </el-form-item>
                <div v-for="(c, i) in form.conditions" :key="'c' + i" class="row">
                    <el-select v-model="c.field" style="width: 150px">
                        <el-option v-for="f in fields" :key="f.value" :label="f.label" :value="f.value" />
                    </el-select>
                    <el-select v-model="c.operator" style="width: 140px">
                        <el-option v-for="o in operators" :key="o.value" :label="o.label" :value="o.value" />
                    </el-select>
                    <el-input v-model="c.value" placeholder="value" maxlength="500" style="flex: 1" />
                    <el-button icon="Delete" :disabled="form.conditions.length <= 1" @click="form.conditions.splice(i, 1)" />
                </div>
                <el-button size="small" icon="Plus" @click="addCondition">Add condition</el-button>

                <el-form-item label="Do" style="margin-top: 12px" />
                <div v-for="(a, i) in form.actions" :key="'a' + i" class="row">
                    <el-select v-model="a.type" style="width: 220px">
                        <el-option v-for="t in actionTypes" :key="t.value" :label="t.label" :value="t.value" />
                    </el-select>
                    <el-select v-if="a.type === 'MoveToFolder' || a.type === 'CopyToFolder'" v-model="a.folder" placeholder="folder" style="flex: 1">
                        <el-option v-for="f in folders" :key="f.id" :label="f.path" :value="f.path" />
                    </el-select>
                    <el-input v-else-if="a.type === 'SetCategory'" v-model="a.category" placeholder="category" maxlength="50" style="flex: 1" />
                    <span v-else style="flex: 1" />
                    <el-button icon="Delete" :disabled="form.actions.length <= 1" @click="form.actions.splice(i, 1)" />
                </div>
                <el-button size="small" icon="Plus" @click="addAction">Add action</el-button>

                <div class="row" style="margin-top: 12px">
                    <el-checkbox v-model="form.stopProcessing">Stop processing more rules</el-checkbox>
                    <el-checkbox v-model="form.isEnabled">Enabled</el-checkbox>
                </div>

                <el-alert v-if="testResult" type="info" :closable="false" show-icon class="test-result"
                          :title="`${testResult.matched} of the ${testResult.scanned} latest messages match (nothing was changed)`">
                    <div v-for="s in testResult.samples" :key="s.id" class="sample">{{ s.from }}: {{ s.subject }}</div>
                </el-alert>
            </el-form>
        </div>
        <template #footer v-if="editing">
            <el-button @click="cancelEdit">Cancel</el-button>
            <el-button @click="test" :loading="busy">Test on my mail</el-button>
            <el-button type="primary" @click="save" :loading="busy">Save</el-button>
        </template>
    </el-dialog>
</template>

<script lang="ts">
    import { Component, Prop, Vue, toNative } from "vue-facing-decorator";
    import { ElMessageBox, ElNotification } from "element-plus";
    import MailFoldersController, { UserFolder } from "@/ApiClient/MailFoldersController";
    import MailRulesController, { MailRule, MailRuleDraft, MailRuleInput, MailRuleTestResult } from "@/ApiClient/MailRulesController";

    @Component({ emits: ["closed"] })
    class MailRules extends Vue {
        /** Podpowiedź z menu kontekstowego wiadomości („Create rule from message”): otwiera od razu edytor. */
        @Prop({ default: null })
        draft!: MailRuleDraft | null;

        visible = true;
        rules: MailRule[] = [];
        folders: UserFolder[] = [];
        error = "";
        busy = false;
        editing = false;
        editingId: string | null = null;
        testResult: MailRuleTestResult | null = null;
        form: MailRuleInput = this.blank();

        readonly fields = [
            { value: "Sender", label: "Sender" },
            { value: "SenderDomain", label: "Sender domain" },
            { value: "Recipient", label: "Recipient" },
            { value: "Subject", label: "Subject" },
            { value: "Body", label: "Body" },
        ];
        readonly operators = [
            { value: "Contains", label: "contains" },
            { value: "Equals", label: "equals" },
            { value: "StartsWith", label: "starts with" },
            { value: "EndsWith", label: "ends with" },
        ];
        readonly actionTypes = [
            { value: "MoveToFolder", label: "Move to folder" },
            { value: "CopyToFolder", label: "Copy to folder" },
            { value: "MarkRead", label: "Mark as read" },
            { value: "MarkImportant", label: "Mark as important" },
            { value: "SetCategory", label: "Assign category" },
            { value: "DeleteFromMyMailbox", label: "Delete (from my mailbox only)" },
        ];

        blank(): MailRuleInput {
            return {
                name: "", isEnabled: true, stopProcessing: false, matchAll: true,
                conditions: [{ field: "Sender", operator: "Contains", value: "" }],
                actions: [{ type: "MoveToFolder", folder: null }],
            };
        }

        async mounted() {
            await this.load();
            if (this.draft) {
                this.form = this.blank();
                this.form.name = this.draft.name;
                this.form.conditions = [{ field: "Sender", operator: "Equals", value: this.draft.senderAddress }];
                this.editing = true;
            }
        }

        async load() {
            try {
                [this.rules, this.folders] = await Promise.all([new MailRulesController().list(), new MailFoldersController().list()]);
            } catch (e: any) {
                this.error = this.message(e, "Could not load rules.");
            }
        }

        describeConditions(rule: MailRule): string {
            const join = rule.matchAll ? " AND " : " OR ";
            return rule.conditions.map(c => `${this.label(this.fields, c.field)} ${this.label(this.operators, c.operator)} "${c.value}"`).join(join);
        }

        describeActions(rule: MailRule): string {
            return rule.actions.map(a => {
                const base = this.label(this.actionTypes, a.type);
                return a.folder ? `${base}: ${a.folder}` : a.category ? `${base}: ${a.category}` : base;
            }).join(", ");
        }

        private label(list: { value: string; label: string }[], value: string): string {
            return list.find(x => x.value === value)?.label ?? value;
        }

        create() {
            this.form = this.blank();
            this.editingId = null;
            this.testResult = null;
            this.editing = true;
        }

        edit(rule: MailRule) {
            this.form = JSON.parse(JSON.stringify({
                name: rule.name, priority: rule.priority, isEnabled: rule.isEnabled, stopProcessing: rule.stopProcessing,
                matchAll: rule.matchAll, conditions: rule.conditions, actions: rule.actions,
            }));
            this.editingId = rule.id;
            this.testResult = null;
            this.editing = true;
        }

        cancelEdit() {
            this.editing = false;
            this.editingId = null;
            this.testResult = null;
        }

        addCondition() {
            this.form.conditions.push({ field: "Sender", operator: "Contains", value: "" });
        }

        addAction() {
            this.form.actions.push({ type: "MarkRead" });
        }

        async save() {
            this.busy = true;
            try {
                const controller = new MailRulesController();
                if (this.editingId) {
                    await controller.update(this.editingId, this.form);
                } else {
                    await controller.create(this.form);
                }
                this.cancelEdit();
                await this.load();
            } catch (e: any) {
                this.report(e);
            } finally {
                this.busy = false;
            }
        }

        async test() {
            this.busy = true;
            try {
                this.testResult = await new MailRulesController().test(this.form);
            } catch (e: any) {
                this.report(e);
            } finally {
                this.busy = false;
            }
        }

        async toggle(rule: MailRule, enabled: boolean) {
            try {
                await new MailRulesController().update(rule.id, { ...rule, isEnabled: enabled });
                await this.load();
            } catch (e: any) {
                this.report(e);
            }
        }

        async move(rule: MailRule, delta: number) {
            const index = this.rules.indexOf(rule);
            const target = index + delta;
            if (target < 0 || target >= this.rules.length) {
                return;
            }

            // Kolejność po zamianie; priorytety przepisujemy jako kolejne liczby, więc równe wartości też się rozstrzygają.
            const ordered = [...this.rules];
            [ordered[index], ordered[target]] = [ordered[target], ordered[index]];
            try {
                const controller = new MailRulesController();
                for (let i = 0; i < ordered.length; i++) {
                    if (ordered[i].priority !== i) {
                        await controller.update(ordered[i].id, { ...ordered[i], priority: i });
                    }
                }
                await this.load();
            } catch (e: any) {
                this.report(e);
            }
        }

        async run(rule: MailRule) {
            try {
                await ElMessageBox.confirm(`Apply "${rule.name}" to your latest existing messages? This changes your own view of matching messages.`, "Run rule",
                    { confirmButtonText: "Run", cancelButtonText: "Cancel", type: "warning" });
                const result = await new MailRulesController().run(rule.id);
                ElNotification.success({ title: "Rule", message: `${result.matched} of ${result.scanned} messages matched and were processed.` });
            } catch (e: any) {
                this.report(e);
            }
        }

        async remove(rule: MailRule) {
            try {
                await ElMessageBox.confirm(`Delete rule "${rule.name}"?`, "Delete rule", { confirmButtonText: "Delete", cancelButtonText: "Cancel", type: "warning" });
                await new MailRulesController().remove(rule.id);
                await this.load();
            } catch (e: any) {
                this.report(e);
            }
        }

        private message(e: any, fallback: string): string {
            return e?.response?.data?.title || e?.message || fallback;
        }

        private report(e: any) {
            if (e === "cancel" || e === "close" || e?.action) {
                return;
            }

            ElNotification.error({ title: "Mail rules", message: this.message(e, "Operation failed.") });
        }
    }

    export default toNative(MailRules);
</script>

<style scoped>
    .hint { color: var(--el-text-color-secondary); font-size: 12px; margin-top: 0; }
    .row { display: flex; align-items: center; gap: 8px; margin-bottom: 6px; }
    .new-rule { margin-top: 12px; }
    .test-result { margin-top: 12px; }
    .sample { font-size: 12px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>
