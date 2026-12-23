<template>
    <div class="diagnostics vfillpanel">
        <div class="toolbar">
            <el-button id="diagnostics-refresh" icon="Refresh" :loading="loading" @click="refresh">Refresh</el-button>
            <el-button id="diagnostics-run-retention" :loading="runningRetention" @click="runRetention">Run retention now</el-button>
            <el-button id="diagnostics-integrity" :loading="checking" @click="integrityCheck">Check database</el-button>
            <helplink article="diagnostics-screen" />
        </div>

        <el-alert v-if="error" type="error" show-icon :title="error" class="diag-alert" @close="error = ''" />
        <el-alert v-if="integrity" :type="integrity.ok ? 'success' : 'error'" show-icon class="diag-alert" id="diagnostics-integrity-result"
                  :title="integrity.ok ? `Database check OK (${integrity.durationMs} ms)` : 'Database check found problems'"
                  :description="integrity.ok ? '' : integrity.messages.join('; ')" @close="integrity = null" />

        <div v-if="report" class="diag-body" v-loading="loading">
            <div id="diagnostics-warnings">
                <el-alert v-for="(w, i) in report.warnings" :key="i" type="warning" :closable="false" show-icon :title="w" class="diag-alert diag-warning" />
                <el-alert v-if="report.warnings.length === 0" type="success" :closable="false" show-icon title="No problems detected" class="diag-alert" />
            </div>

            <el-descriptions title="Application" :column="2" border size="small" class="diag-section">
                <el-descriptions-item label="Version">{{ report.application.informationalVersion || report.application.version }}</el-descriptions-item>
                <el-descriptions-item label="Uptime">{{ formatDuration(report.application.uptimeSeconds) }}</el-descriptions-item>
                <el-descriptions-item label="Runtime">{{ report.application.framework }} ({{ report.application.processArchitecture }})</el-descriptions-item>
                <el-descriptions-item label="OS">{{ report.application.operatingSystem }}</el-descriptions-item>
                <el-descriptions-item label="Memory">{{ formatBytes(report.application.workingSetBytes) }}</el-descriptions-item>
                <el-descriptions-item label="Servers">
                    SMTP {{ onOff(report.application.smtpRunning) }}, IMAP {{ onOff(report.application.imapRunning) }}, POP3 {{ onOff(report.application.pop3Running) }}
                </el-descriptions-item>
            </el-descriptions>

            <el-descriptions title="Database and data" :column="2" border size="small" class="diag-section" id="diagnostics-data">
                <el-descriptions-item label="Location">{{ report.database.location }}</el-descriptions-item>
                <el-descriptions-item label="File size">{{ report.database.inMemory ? "—" : formatBytes((report.database.fileSizeBytes || 0) + (report.database.walSizeBytes || 0)) }}</el-descriptions-item>
                <el-descriptions-item label="Messages">{{ report.data.messages }} in {{ report.data.mailboxes }} mailbox(es), {{ formatBytes(report.data.messageStorageBytes) }}</el-descriptions-item>
                <el-descriptions-item label="Oldest / newest">{{ formatDate(report.data.oldestMessage) }} / {{ formatDate(report.data.newestMessage) }}</el-descriptions-item>
                <el-descriptions-item label="Users">{{ report.data.enabledUsers }} enabled of {{ report.data.users }} ({{ report.data.administrators }} admin, {{ report.data.lockedOutUsers }} locked)</el-descriptions-item>
                <el-descriptions-item label="Access rules / sessions">{{ report.data.accessRules }} / {{ report.data.sessions }}</el-descriptions-item>
                <el-descriptions-item label="Last migration">{{ report.database.lastMigration }}</el-descriptions-item>
                <el-descriptions-item label="Relay">{{ report.relay.enabled ? "enabled" : "disabled" }}{{ report.relay.enabled && !report.relay.externalDeliveryAllowed ? " (no SMTP server configured)" : "" }}</el-descriptions-item>
            </el-descriptions>

            <el-descriptions title="Retention" :column="2" border size="small" class="diag-section" id="diagnostics-retention">
                <el-descriptions-item label="Messages">
                    {{ report.retention.messageRetentionDays > 0 ? `${report.retention.messageRetentionDays} days` : "keep forever" }},
                    {{ report.retention.numberOfMessagesToKeep > 0 ? `max ${report.retention.numberOfMessagesToKeep} per mailbox` : "no count limit" }}
                </el-descriptions-item>
                <el-descriptions-item label="Storage limit">
                    {{ report.retention.messageRetentionMaxStorageMb > 0 ? `${report.retention.messageRetentionMaxStorageMb} MB (${report.retention.overflowAction})` : "none" }}
                </el-descriptions-item>
                <el-descriptions-item label="Audit log">{{ report.retention.auditRetentionDays > 0 ? `${report.retention.auditRetentionDays} days` : "keep forever" }}</el-descriptions-item>
                <el-descriptions-item label="Schedule">every {{ report.retention.checkIntervalMinutes }} min, next {{ formatDate(report.retention.nextRunAt) }}</el-descriptions-item>
                <el-descriptions-item label="Last run" :span="2">
                    <template v-if="report.retention.lastRun">
                        <span id="diagnostics-last-run">
                            {{ formatDate(report.retention.lastRun.finishedAt) }} ({{ report.retention.lastRun.trigger }}):
                            {{ report.retention.lastRun.messagesDeletedByAge }} by age,
                            {{ report.retention.lastRun.messagesDeletedByStorage }} by storage,
                            {{ report.retention.lastRun.messagesDeletedByCountLimit }} by count limit,
                            {{ report.retention.lastRun.auditEventsDeleted }} audit events
                            <span v-if="report.retention.lastRun.error" class="diag-error">— {{ report.retention.lastRun.error }}</span>
                        </span>
                    </template>
                    <template v-else>not run yet</template>
                </el-descriptions-item>
            </el-descriptions>

            <el-descriptions title="Audit log" :column="2" border size="small" class="diag-section">
                <el-descriptions-item label="Events">{{ report.audit.events }}</el-descriptions-item>
                <el-descriptions-item label="Oldest / newest">{{ formatDate(report.audit.oldestEvent) }} / {{ formatDate(report.audit.newestEvent) }}</el-descriptions-item>
                <el-descriptions-item label="Failed logins (24 h)">{{ report.audit.failedLoginsLast24h }}</el-descriptions-item>
                <el-descriptions-item label="Write failures since start">{{ report.audit.writeFailuresSinceStart }}</el-descriptions-item>
            </el-descriptions>

            <el-descriptions v-if="report.fileLog" title="Log files" :column="2" border size="small" class="diag-section" id="diagnostics-filelog">
                <el-descriptions-item label="State">{{ report.fileLog.enabled ? `on (${report.fileLog.format})` : "off" }}</el-descriptions-item>
                <el-descriptions-item label="Folder">{{ report.fileLog.directory }}</el-descriptions-item>
                <el-descriptions-item label="Files">{{ report.fileLog.files }} ({{ formatBytes(report.fileLog.sizeBytes) }})</el-descriptions-item>
                <el-descriptions-item label="Last write">{{ formatDate(report.fileLog.lastWriteAt) }}</el-descriptions-item>
                <el-descriptions-item label="Events since start">{{ report.fileLog.eventsWritten }} written, {{ report.fileLog.eventsDropped }} lost</el-descriptions-item>
                <el-descriptions-item label="Problem">{{ report.fileLog.error || "none" }}</el-descriptions-item>
            </el-descriptions>

            <h4 class="diag-heading">Listeners</h4>
            <el-table :data="report.listeners" size="small" stripe>
                <el-table-column prop="name" label="Name" min-width="140" />
                <el-table-column prop="protocol" label="Protocol" width="90" />
                <el-table-column prop="endpoint" label="Endpoint" min-width="140" />
                <el-table-column prop="tlsMode" label="TLS" width="100" />
                <el-table-column prop="status" label="Status" width="100" />
                <el-table-column prop="lastError" label="Last error" min-width="200" />
            </el-table>
        </div>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElNotification } from "element-plus";
    import DiagnosticsController, { DiagnosticsReport, IntegrityCheckResult } from "@/ApiClient/DiagnosticsController";

    /** Diagnostyka (etap 14, ADR-034). Widoczna wyłącznie dla roli Administrator. */
    export default defineComponent({
        name: "DiagnosticsPanel",
        data() {
            return {
                report: null as DiagnosticsReport | null,
                integrity: null as IntegrityCheckResult | null,
                loading: false,
                runningRetention: false,
                checking: false,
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
                    this.report = await new DiagnosticsController().get();
                } catch (e: any) {
                    this.error = e?.response?.data?.title || e?.message || "Failed to load diagnostics.";
                } finally {
                    this.loading = false;
                }
            },
            async runRetention() {
                this.runningRetention = true;
                try {
                    const result = await new DiagnosticsController().runRetention();
                    if (result.error) {
                        ElNotification.error({ title: "Retention failed", message: result.error });
                    } else {
                        ElNotification.success({
                            title: "Retention finished",
                            message: `${result.messagesDeletedByAge + result.messagesDeletedByStorage} messages and ${result.auditEventsDeleted} audit events deleted.`,
                        });
                    }
                    await this.refresh();
                } catch (e: any) {
                    this.error = e?.response?.data?.title || e?.message || "Failed to run retention.";
                } finally {
                    this.runningRetention = false;
                }
            },
            async integrityCheck() {
                this.checking = true;
                try {
                    this.integrity = await new DiagnosticsController().integrityCheck();
                } catch (e: any) {
                    this.error = e?.response?.data?.title || e?.message || "Failed to check the database.";
                } finally {
                    this.checking = false;
                }
            },
            formatBytes(bytes: number): string {
                if (!bytes) return "0 B";
                const units = ["B", "KB", "MB", "GB", "TB"];
                let value = bytes;
                let unit = 0;
                while (value >= 1024 && unit < units.length - 1) {
                    value /= 1024;
                    unit++;
                }
                return `${value.toFixed(unit === 0 ? 0 : 1)} ${units[unit]}`;
            },
            formatDate(value: string | null): string {
                return value ? new Date(value).toLocaleString() : "—";
            },
            formatDuration(seconds: number): string {
                const d = Math.floor(seconds / 86400);
                const h = Math.floor((seconds % 86400) / 3600);
                const m = Math.floor((seconds % 3600) / 60);
                return d > 0 ? `${d}d ${h}h ${m}m` : h > 0 ? `${h}h ${m}m` : `${m}m`;
            },
            onOff(value: boolean): string {
                return value ? "running" : "stopped";
            },
        },
    });
</script>

<style scoped>
    .diagnostics {
        display: flex;
        flex-direction: column;
        min-height: 0;
    }

    .toolbar {
        display: flex;
        gap: 6px;
        padding: 6px 0;
    }

    .diag-body {
        flex: 1 1 auto;
        overflow: auto;
        min-height: 0;
        padding-right: 6px;
    }

    .diag-alert {
        margin-bottom: 6px;
    }

    .diag-section {
        margin-top: 12px;
    }

    .diag-heading {
        margin: 16px 0 6px 0;
    }

    .diag-error {
        color: var(--el-color-danger);
    }
</style>
