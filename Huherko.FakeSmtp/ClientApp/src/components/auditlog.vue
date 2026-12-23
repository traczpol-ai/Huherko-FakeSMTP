<template>
    <div class="auditlog vfillpanel">
        <div class="audit-filters">
            <el-input-number v-model="days" :min="1" :max="365" size="small" controls-position="right" :disabled="!!range" style="width: 110px;" title="Show entries from the last N days" @change="onDaysChange" />
            <span class="days-label">days</span>
            <el-date-picker id="audit-range" v-model="range" type="datetimerange" start-placeholder="From" end-placeholder="To" size="small" clearable @change="search(1)" />
            <el-select id="audit-category" v-model="query.category" placeholder="Category" clearable size="small" class="audit-select" @change="search(1)">
                <el-option v-for="c in options.categories" :key="c" :value="c" :label="c" />
            </el-select>
            <el-select id="audit-action" v-model="query.action" placeholder="Event" clearable filterable size="small" class="audit-select-wide" @change="search(1)">
                <el-option v-for="a in visibleActions" :key="a" :value="a" :label="a" />
            </el-select>
            <el-select id="audit-outcome" v-model="query.outcome" placeholder="Outcome" clearable size="small" class="audit-select" @change="search(1)">
                <el-option v-for="o in options.outcomes" :key="o" :value="o" :label="o" />
            </el-select>
            <el-input id="audit-actor" v-model="query.actor" placeholder="Actor" clearable size="small" class="audit-input" @change="search(1)" />
            <el-input id="audit-target" v-model="query.target" placeholder="Target" clearable size="small" class="audit-input" @change="search(1)" />
            <el-input id="audit-ip" v-model="query.sourceIp" placeholder="IP" clearable size="small" class="audit-input" @change="search(1)" />
            <el-button id="audit-refresh" icon="Refresh" size="small" title="Refresh" :loading="loading" @click="search()" />
            <el-button id="audit-export" icon="Download" size="small" @click="exportCsv">CSV</el-button>
            <helplink article="audit-log" />
        </div>

        <el-alert v-if="error" type="error" show-icon :title="error" class="audit-error" @close="error = ''" />

        <el-table id="audit-table" :data="page.items" v-loading="loading" stripe class="fill" empty-text="No audit events" row-key="id" size="small">
            <el-table-column type="expand">
                <template #default="scope">
                    <div class="audit-details">
                        <div v-if="scope.row.targetId"><b>Target ID:</b> {{ scope.row.targetId }}</div>
                        <div v-if="scope.row.actorUserId"><b>Actor ID:</b> {{ scope.row.actorUserId }}</div>
                        <table v-if="scope.row.details" class="audit-details-table">
                            <tr v-for="(value, key) in scope.row.details" :key="key">
                                <th>{{ key }}</th>
                                <td>
                                    <template v-if="Array.isArray(value)">
                                        <div v-for="(item, i) in value" :key="i">{{ item }}</div>
                                        <span v-if="value.length === 0">(none)</span>
                                    </template>
                                    <template v-else>{{ value }}</template>
                                </td>
                            </tr>
                        </table>
                        <div v-else class="audit-muted">No details</div>
                    </div>
                </template>
            </el-table-column>
            <el-table-column label="Time" width="170">
                <template #default="scope">{{ formatDate(scope.row.timestamp) }}</template>
            </el-table-column>
            <el-table-column prop="action" label="Event" min-width="190">
                <template #default="scope"><span class="audit-action">{{ scope.row.action }}</span></template>
            </el-table-column>
            <el-table-column label="Outcome" width="95">
                <template #default="scope">
                    <el-tag size="small" :type="outcomeType(scope.row.outcome)" class="audit-outcome">{{ scope.row.outcome }}</el-tag>
                </template>
            </el-table-column>
            <el-table-column label="Actor" min-width="120">
                <template #default="scope">{{ scope.row.actorName || "—" }}</template>
            </el-table-column>
            <el-table-column label="Target" min-width="170">
                <template #default="scope">
                    <span v-if="scope.row.targetType" class="audit-muted">{{ scope.row.targetType }}:</span>
                    {{ scope.row.targetName || scope.row.targetId || "" }}
                </template>
            </el-table-column>
            <el-table-column prop="channel" label="Channel" width="80" />
            <el-table-column prop="sourceIp" label="IP" width="130" />
        </el-table>

        <el-pagination class="audit-pager" layout="total, prev, pager, next, sizes" :total="page.total" :current-page="page.page"
                       :page-size="page.pageSize" :page-sizes="[25, 50, 100, 200]" small
                       @current-change="search" @size-change="changeSize" />
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import AuditController, { AuditFilterOptions, AuditPage, AuditQuery } from "@/ApiClient/AuditController";

    /** Audit log (etap 14, ADR-033). Tylko odczyt; widoczny wyłącznie dla roli Administrator. */
    export default defineComponent({
        name: "AuditLog",
        data() {
            return {
                loading: false,
                error: "",
                days: parseInt(localStorage.getItem("audit.days") || "1", 10) || 1, // default: last 24 hours
                range: null as [Date, Date] | null,
                query: { category: null, action: null, outcome: null, actor: "", target: "", sourceIp: "", page: 1, pageSize: 50 } as AuditQuery,
                options: { categories: [], actions: [], outcomes: [], channels: [] } as AuditFilterOptions,
                page: { items: [], total: 0, page: 1, pageSize: 50 } as AuditPage,
            };
        },
        computed: {
            visibleActions(): string[] {
                const category = this.query.category;
                return category ? this.options.actions.filter(a => a.startsWith(category + ".")) : this.options.actions;
            },
        },
        async mounted() {
            try {
                this.options = await new AuditController().filters();
            } catch (e: any) {
                this.error = this.describe(e);
            }
            await this.search(1);
        },
        methods: {
            currentQuery(): AuditQuery {
                return {
                    ...this.query,
                    from: this.range?.[0] ? this.range[0].toISOString() : new Date(Date.now() - this.days * 86400000).toISOString(),
                    to: this.range?.[1] ? this.range[1].toISOString() : null,
                };
            },
            onDaysChange() {
                if (!this.days || this.days < 1) {
                    this.days = 1;
                }
                localStorage.setItem("audit.days", String(this.days));
                this.search(1);
            },
            async search(pageNumber?: number) {
                if (pageNumber) {
                    this.query.page = pageNumber;
                }
                this.loading = true;
                this.error = "";
                try {
                    this.page = await new AuditController().search(this.currentQuery());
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
                window.open(new AuditController().exportUrl(this.currentQuery()), "_blank");
            },
            outcomeType(outcome: string): string {
                return outcome === "Success" ? "success" : outcome === "Denied" ? "warning" : "danger";
            },
            formatDate(value: string): string {
                return value ? new Date(value).toLocaleString() : "";
            },
            describe(e: any): string {
                const data = e?.response?.data;
                if (data?.errors) {
                    return Object.values(data.errors).flat().join(" ");
                }
                return data?.title || e?.message || "Failed to load the audit log.";
            },
        },
    });
</script>

<style scoped>
    .days-label {
        font-size: 12px;
    }

    .auditlog {
        display: flex;
        flex-direction: column;
        min-height: 0;
    }

    .auditlog #audit-table {
        flex: 1 1 auto;
        min-height: 0;
        width: 100%;
    }

    .audit-filters {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
        padding: 6px 0;
        align-items: center;
    }

    .audit-select {
        width: 130px;
    }

    .audit-select-wide {
        width: 230px;
    }

    .audit-input {
        width: 130px;
    }

    .audit-error {
        margin-bottom: 6px;
    }

    .audit-muted {
        color: var(--el-text-color-secondary);
    }

    .audit-details {
        padding: 4px 24px;
        font-size: 0.9em;
    }

    .audit-details-table th {
        text-align: left;
        vertical-align: top;
        padding-right: 12px;
        font-weight: 600;
        white-space: nowrap;
    }

    .audit-action {
        font-family: monospace;
    }

    .audit-pager {
        padding-top: 6px;
    }
</style>
