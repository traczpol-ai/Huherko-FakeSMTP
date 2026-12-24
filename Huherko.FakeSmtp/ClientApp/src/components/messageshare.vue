<template>
    <el-dialog v-model="visible" title="Who can see this message" width="560px" append-to-body align-center destroy-on-close @closed="$emit('closed')">
        <template #header="{ titleId, titleClass }"><span :id="titleId" :class="titleClass">Who can see this message</span><helplink article="share-messages" /></template>
        <div class="messageshare">
            <el-alert v-if="error" type="error" :title="error" show-icon :closable="false" />
            <template v-if="!notManageable">
                <p class="hint">
                    You decide who can see this imported message. Administrators can always see it. Hidden (Bcc) recipients are not
                    shown to the people you share with. Revoking access takes effect immediately in the web interface, IMAP, POP3 and exports.
                </p>
                <ul class="sharelist">
                    <li v-for="s in shares" :key="s.grantId" class="share">
                        <el-icon v-if="s.userGroupId"><UserFilled /></el-icon>
                        <el-icon v-else><User /></el-icon>
                        <span class="name">{{ s.userName || s.groupName }}</span>
                        <span v-if="s.userGroupId" class="tag">group</span>
                        <span v-if="s.isOwner" class="tag">owner</span>
                        <el-button v-else size="small" type="danger" link :loading="busy" @click="revoke(s)">Revoke</el-button>
                    </li>
                </ul>
                <el-form label-position="top" size="small" @submit.prevent>
                    <el-form-item label="Give access to users">
                        <el-select v-model="userIds" multiple filterable clearable collapse-tags-tooltip placeholder="Select users" style="width: 100%">
                            <el-option v-for="u in availableUsers" :key="u.id" :label="u.userName" :value="u.id" />
                        </el-select>
                    </el-form-item>
                    <el-form-item label="Give access to user groups">
                        <el-select v-model="groupIds" multiple filterable clearable collapse-tags-tooltip placeholder="Select groups" style="width: 100%">
                            <el-option v-for="g in availableGroups" :key="g.id" :label="g.name" :value="g.id" />
                        </el-select>
                    </el-form-item>
                </el-form>
            </template>
        </div>
        <template #footer>
            <el-button @click="visible = false">Close</el-button>
            <el-button v-if="!notManageable" type="primary" :disabled="userIds.length + groupIds.length === 0" :loading="busy" @click="add">Give access</el-button>
        </template>
    </el-dialog>
</template>

<script lang="ts">
    import { Component, Vue, Prop, toNative } from "vue-facing-decorator";
    import MessageTransferController, { ImportTargets, MessageShare } from "@/ApiClient/MessageTransferController";

    /** ADR-089: właściciel zaimportowanej wiadomości dodaje i cofa dostęp użytkownikom i grupom. */
    @Component({ emits: ["closed"] })
    class MessageShareDialog extends Vue {
        @Prop({ required: true }) messageId!: string;

        visible = true;
        busy = false;
        error = "";
        notManageable = false;
        shares: MessageShare[] = [];
        userIds: string[] = [];
        groupIds: number[] = [];
        targets: ImportTargets = { users: [], groups: [] };

        get availableUsers() {
            const have = new Set(this.shares.map(s => s.userId));
            return this.targets.users.filter(u => !have.has(u.id));
        }

        get availableGroups() {
            const have = new Set(this.shares.map(s => s.userGroupId));
            return this.targets.groups.filter(g => !have.has(g.id));
        }

        async mounted() {
            const api = new MessageTransferController();
            try {
                this.shares = (await api.shares(this.messageId)).shares;
                this.targets = await api.targets();
            } catch (e: any) {
                if (e?.response?.status === 404) {
                    this.notManageable = true;
                    this.error = "Only the person who imported this message (or an administrator) can manage who sees it. Messages received over SMTP follow the access rules set by the administrator.";
                } else {
                    this.error = e?.response?.data?.title || e?.message || "Could not load access.";
                }
            }
        }

        async add() {
            await this.run(() => new MessageTransferController().share(this.messageId, this.userIds, this.groupIds), true);
        }

        async revoke(s: MessageShare) {
            await this.run(() => new MessageTransferController().revokeShare(this.messageId, s.grantId), false);
        }

        private async run(call: () => Promise<{ shares: MessageShare[] }>, clear: boolean) {
            this.busy = true;
            this.error = "";
            try {
                this.shares = (await call()).shares;
                if (clear) {
                    this.userIds = [];
                    this.groupIds = [];
                }
            } catch (e: any) {
                this.error = e?.response?.data?.title || e?.message || "The change failed.";
            } finally {
                this.busy = false;
            }
        }
    }

    export default toNative(MessageShareDialog);
</script>

<style scoped>
    .hint { color: var(--el-text-color-secondary); font-size: 12px; margin-top: 0; }
    .sharelist { list-style: none; padding: 0; margin: 0 0 12px 0; }
    .share { display: flex; align-items: center; gap: 8px; padding: 4px 0; }
    .share .name { flex: 1; }
    .tag { font-size: 11px; color: var(--el-text-color-secondary); }
</style>
