<template>
    <div class="readlog vfillpanel">
        <div class="readlog-filters">
            <el-input-number v-model="days" :min="1" :max="365" size="small" controls-position="right" :disabled="!!range" style="width: 110px;" title="Show entries from the last N days" @change="onDaysChange" />
            <span class="days-label">days</span>
            <el-date-picker id="readlog-range" v-model="range" type="datetimerange" start-placeholder="From" end-placeholder="To" size="small" clearable @change="search(1)" />
            <el-select id="readlog-kind" v-model="query.kind" placeholder="Kind" clearable size="small" class="readlog-select" @change="search(1)">
                <el-option v-for="k in options.kinds" :key="k" :value="k" :label="k" />
            </el-select>
            <el-select id="readlog-channel" v-model="query.channel" placeholder="Channel" clearable size="small" class="readlog-select" @change="search(1)">
                <el-option v-for="c in options.channels" :key="c" :value="c" :label="c" />
            </el-select>
            <el-select id="readlog-scope" v-model="scope" placeholder="Scope" clearable size="small" class="readlog-select-wide" @change="search(1)">
                <el-option value="admin" label="Administrator, outside own scope" />
                <el-option value="own" label="Own scope" />
            </el-select>
            <el-input id="readlog-actor" v-model="query.actor" placeholder="Reader" clearable size="small" class="readlog-input" @change="search(1)" />
            <el-input id="readlog-mailbox" v-model="query.mailbox" placeholder="Mailbox" clearable size="small" class="readlog-input" @change="search(1)" />
            <el-input id="readlog-folder" v-model="query.folder" placeholder="Folder" clearable size="small" class="readlog-input" @change="search(1)" />
            <el-input id="readlog-text" v-model="query.text" placeholder="Subject or sender" clearable size="small" class="readlog-input-wide" @change="search(1)" />
            <el-input id="readlog-recipient" v-model="query.recipient" placeholder="Recipient" clearable size="small" class="readlog-input" @change="search(1)" />
            <el-input id="readlog-message" v-model="query.messageId" placeholder="Message ID" clearable size="small" class="readlog-input-wide" @change="search(1)" />
            <el-input id="readlog-ip" v-model="query.sourceIp" placeholder="IP" clearable size="small" class="readlog-input" @change="search(1)" />
            <el-button id="readlog-refresh" icon="Refresh" size="small" title="Refresh" :loading="loading" @click="search()" />
            <el-button id="readlog-export" icon="Download" size="small" @click="exportCsv">CSV</el-button>
            <helplink article="read-log" />
        </div>

        <el-alert v-if="error" type="error" show-icon :title="error" class="readlog-error" @close="error = ''" />

        <el-table id="readlog-table" :data="page.items" v-loading="loading" stripe class="fill" empty-text="No message reads" row-key="id" size="small">
            <el-table-column type="expand">
                <template #default="scope">
                    <div class="readlog-details">
                        <div v-if="scope.row.messageId"><b>Message ID:</b> {{ scope.row.messageId }}</div>
                        <div v-if="scope.row.actorUserId"><b>Reader ID:</b> {{ scope.row.actorUserId }}</div>
                        <div v-if="scope.row.receivedDate"><b>Received:</b> {{ formatDate(scope.row.receivedDate) }}</div>
                        <table v-if="scope.row.details" class="readlog-details-table">
                            <tr v-for="(value, key) in scope.row.details" :key="key">
                                <th>{{ key }}</th>
                                <td>
                                    <template v-if="Array.isArray(value)">
                                        <div v-for="(item, i) in value" :key="i">{{ item }}</div>
                                    </template>
                                    <template v-else>{{ value }}</template>
                                </td>
                            </tr>
                        </table>
                    </div>
                </template>
            </el-table-column>
            <el-table-column label="Time" width="170">
                <template #default="scope">{{ formatDate(scope.row.timestamp) }}</template>
            </el-table-column>
            <el-table-column label="Reader" min-width="110">
                <template #default="scope">{{ scope.row.actorName || "—" }}</template>
            </el-table-column>
            <el-table-column label="Kind" width="80">
                <template #default="scope"><span class="readlog-kind">{{ scope.row.kind }}</span></template>
            </el-table-column>
            <el-table-column label="Message" min-width="220">
                <template #default="scope">
                    <template v-if="scope.row.messageCount === 1">{{ scope.row.subject || "(no subject)" }}</template>
                    <template v-else>{{ scope.row.messageCount }} messages</template>
                    <el-tag v-if="scope.row.adminOnly" size="small" type="warning" class="readlog-admin">admin, outside own scope</el-tag>
                </template>
            </el-table-column>
            <el-table-column label="Received" width="170">
                <template #default="scope">{{ scope.row.receivedDate ? formatDate(scope.row.receivedDate) : "" }}</template>
            </el-table-column>
            <el-table-column label="From" min-width="150">
                <template #default="scope">{{ scope.row.fromAddress || "" }}</template>
            </el-table-column>
            <el-table-column label="To" min-width="150">
                <template #default="scope">{{ scope.row.recipients || "" }}</template>
            </el-table-column>
            <el-table-column label="Mailbox / folder" min-width="140">
                <template #default="scope">
                    <template v-if="scope.row.mailbox">{{ scope.row.mailbox }} / {{ scope.row.folder }}</template>
                </template>
            </el-table-column>
            <el-table-column prop="channel" label="Channel" width="80" />
            <el-table-column prop="sourceIp" label="IP" width="130" />
        </el-table>

        <el-pagination class="readlog-pager" layout="total, prev, pager, next, sizes" :total="page.total" :current-page="page.page"
                       :page-size="page.pageSize" :page-sizes="[25, 50, 100, 200]" small
                       @current-change="search" @size-change="changeSize" />
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import MessageReadLogController, { MessageReadLogFilterOptions, MessageReadLogPage, MessageReadLogQuery } from "@/ApiClient/MessageReadLogController";

    /** Log odczytów wiadomości (ADR-088). Tylko odczyt; widoczny wyłącznie dla roli Administrator. */
    export default defineComponent({
        name: "MessageReadLog",
        data() {
            return {
                loading: false,
                error: "",
                days: parseInt(localStorage.getItem("readlog.days") || "1", 10) || 1, // default: last 24 hours
                range: null as [Date, Date] | null,
                scope: null as string | null,
                query: { kind: null, channel: null, actor: "", mailbox: "", folder: "", text: "", recipient: "", messageId: "", sourceIp: "", page: 1, pageSize: 50 } as MessageReadLogQuery,
                options: { kinds: [], channels: [] } as MessageReadLogFilterOptions,
                page: { items: [], total: 0, page: 1, pageSize: 50 } as MessageReadLogPage,
            };
        },
        async mounted() {
            try {
                this.options = await new MessageReadLogController().filters();
            } catch (e: any) {
                this.error = this.describe(e);
            }
            await this.search(1);
        },
        methods: {
            currentQuery(): MessageReadLogQuery {
                return {
                    ...this.query,
                    adminOnly: this.scope === "admin" ? true : this.scope === "own" ? false : null,
                    from: this.range?.[0] ? this.range[0].toISOString() : new Date(Date.now() - this.days * 86400000).toISOString(),
                    to: this.range?.[1] ? this.range[1].toISOString() : null,
                };
            },
            onDaysChange() {
                if (!this.days || this.days < 1) {
                    this.days = 1;
                }
                localStorage.setItem("readlog.days", String(this.days));
                this.search(1);
            },
            async search(pageNumber?: number) {
                if (pageNumber) {
                    this.query.page = pageNumber;
                }
                this.loading = true;
                this.error = "";
                try {
                    this.page = await new MessageReadLogController().search(this.currentQuery());
                } catch (e: any) {
                    this.error = this.describe(e);
                } finally {
                    this.loading = false;
                }
            },
            async changeSize(size: number) {
                this.query.pageSize = size;
                await this.search(1);
            },
            exportCsv() {
                window.open(new MessageReadLogController().exportUrl(this.currentQuery()), "_blank");
            },
            formatDate(value: string): string {
                return value ? new Date(value).toLocaleString() : "";
            },
            describe(e: any): string {
                const data = e?.response?.data;
                if (data?.errors) {
                    return Object.values(data.errors).flat().join(" ");
                }
                return data?.title || e?.message || "Failed to load the message read log.";
            },
        },
    });
</script>

<style scoped>
    .days-label {
        font-size: 12px;
    }

    .readlog {
        display: flex;
        flex-direction: column;
        min-height: 0;
    }

    .readlog #readlog-table {
        flex: 1 1 auto;
        min-height: 0;
        width: 100%;
    }

    .readlog-filters {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
        padding: 6px 0;
        align-items: center;
    }

    .readlog-select {
        width: 110px;
    }

    .readlog-select-wide {
        width: 230px;
    }

    .readlog-input {
        width: 120px;
    }

    .readlog-input-wide {
        width: 170px;
    }

    .readlog-error {
        margin-bottom: 6px;
    }

    .readlog-details {
        padding: 4px 24px;
        font-size: 0.9em;
    }

    .readlog-details-table th {
        text-align: left;
        vertical-align: top;
        padding-right: 12px;
        font-weight: 600;
        white-space: nowrap;
    }

    .readlog-kind {
        font-family: monospace;
    }

    .readlog-admin {
        margin-left: 6px;
    }

    .readlog-pager {
        padding-top: 6px;
    }
</style>
