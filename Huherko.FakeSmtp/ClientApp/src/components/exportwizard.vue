<template>
    <el-dialog v-model="visible" width="880px" append-to-body align-center destroy-on-close @closed="onClosed">
        <template #header><span class="el-dialog__title">Export messages</span><helplink page="user" section="exporting-messages" /></template>
        <el-steps :active="step" finish-status="success" simple class="export-steps">
            <el-step title="Format" />
            <el-step title="Scope" />
            <el-step title="Fields" />
            <el-step title="Options" />
            <el-step title="Summary" />
            <el-step title="Export" />
        </el-steps>

        <el-alert v-for="(e, i) in errors" :key="i" type="error" :title="e" show-icon :closable="false" class="export-alert" />

        <div class="export-body" v-loading="loading">
            <!-- 1: format -->
            <div v-if="step === 0">
                <el-alert v-if="info && info.formats.length === 0" type="warning" show-icon :closable="false"
                          title="You have no export permission. Ask an administrator for EXPORT_* access." />
                <el-radio-group v-model="format" id="export-format">
                    <el-radio v-for="f in availableFormats" :key="f" :value="f" border>{{ f.toUpperCase() }}</el-radio>
                </el-radio-group>
                <div class="export-hint">
                    EML and MSG: one file per message in a ZIP (folders kept as directories). CSV and XLSX: one row per message with the columns you choose. PDF: readable documents, one combined file or one per message. PST: an Outlook data file with the folder structure.
                </div>
                <el-form-item v-if="templates.length" label="Start from a template" class="export-template">
                    <el-select v-model="templateId" clearable placeholder="No template" @change="applyTemplate">
                        <el-option v-for="t in templates" :key="t.id" :label="t.name + (t.isGlobal ? ' (global)' : '')" :value="t.id" />
                    </el-select>
                </el-form-item>
            </div>

            <!-- 2: scope -->
            <div v-else-if="step === 1">
                <el-radio-group v-model="mode" id="export-scope" class="export-vertical">
                    <el-radio value="selected" :disabled="selectedIds.length === 0">Selected messages ({{ selectedIds.length }})</el-radio>
                    <el-radio value="folders" :disabled="!folder">Current folder: {{ folder || "none" }}</el-radio>
                    <el-radio value="folders-sub" :disabled="!folder">Current folder with subfolders</el-radio>
                    <el-radio value="search" :disabled="!searchTerms">Search results for "{{ searchTerms }}"</el-radio>
                    <el-radio value="all">All messages available to me</el-radio>
                </el-radio-group>
                <el-form label-position="top" class="export-form" @submit.prevent>
                    <el-form-item label="Date range (received, optional)">
                        <el-date-picker v-model="dateRange" type="daterange" range-separator="to" start-placeholder="From" end-placeholder="To" />
                    </el-form-item>
                    <el-form-item v-if="canExportOthers && users.length" label="Export the mailbox of another user (optional)">
                        <el-select v-model="targetUserId" clearable filterable placeholder="My own messages">
                            <el-option v-for="u in users" :key="u.id" :label="u.userName" :value="u.id" />
                        </el-select>
                    </el-form-item>
                </el-form>
            </div>

            <!-- 3: fields -->
            <div v-else-if="step === 2">
                <div v-if="isTabular">
                    <div class="export-fields-actions">
                        <el-button size="small" @click="selectAll">Select all</el-button>
                        <el-button size="small" @click="selectNone">Clear all</el-button>
                        <el-button size="small" @click="selectDefaults">Default set</el-button>
                    </div>
                    <div class="export-fields">
                        <div v-for="c in orderedColumns" :key="c.key" class="export-field">
                            <el-checkbox :model-value="chosen.includes(c.key)" @change="toggle(c.key)">{{ c.label }}</el-checkbox>
                            <span v-if="chosen.includes(c.key)" class="export-move">
                                <el-button size="small" link icon="ArrowUp" :disabled="chosen.indexOf(c.key) === 0" @click="move(c.key, -1)" title="Move up" />
                                <el-button size="small" link icon="ArrowDown" :disabled="chosen.indexOf(c.key) === chosen.length - 1" @click="move(c.key, 1)" title="Move down" />
                            </span>
                        </div>
                    </div>
                </div>
                <div v-else class="export-hint">This format has no column selection.</div>
            </div>

            <!-- 4: options -->
            <div v-else-if="step === 3">
                <el-form label-position="top" @submit.prevent>
                    <template v-if="format === 'csv'">
                        <el-form-item label="Separator">
                            <el-radio-group v-model="delimiter"><el-radio value="comma">Comma</el-radio><el-radio value="semicolon">Semicolon</el-radio></el-radio-group>
                        </el-form-item>
                        <el-form-item label="Encoding"><span>UTF-8</span><el-checkbox v-model="bom" class="export-inline">Add BOM (for Excel)</el-checkbox></el-form-item>
                    </template>
                    <template v-if="isTabular">
                        <el-form-item><el-checkbox v-model="header">Column headers</el-checkbox></el-form-item>
                    </template>
                    <template v-if="format === 'xlsx'">
                        <el-form-item><el-checkbox v-model="sheetPerFolder">Separate sheet for each folder</el-checkbox></el-form-item>
                    </template>
                    <template v-if="format === 'pdf'">
                        <el-form-item label="Result">
                            <el-radio-group v-model="pdfMode">
                                <el-radio value="combined">One PDF with all messages</el-radio>
                                <el-radio value="zip">One PDF per message (ZIP)</el-radio>
                            </el-radio-group>
                        </el-form-item>
                        <el-form-item label="Page orientation">
                            <el-radio-group v-model="orientation"><el-radio value="portrait">Portrait</el-radio><el-radio value="landscape">Landscape</el-radio></el-radio-group>
                        </el-form-item>
                        <el-form-item label="Header of each message">
                            <el-checkbox v-model="pdfHeaders">From, To, Cc, Bcc, date</el-checkbox>
                            <el-checkbox v-model="pdfMessageId">Message-ID</el-checkbox>
                            <el-checkbox v-model="pdfFolder">Folder</el-checkbox>
                            <el-checkbox v-model="pdfExportDate">Export date</el-checkbox>
                        </el-form-item>
                        <el-form-item label="Document">
                            <el-checkbox v-model="pdfPageNumbers">Page numbers</el-checkbox>
                            <el-checkbox v-model="pdfTitlePage" :disabled="pdfMode === 'zip'">Title page</el-checkbox>
                            <el-checkbox v-model="pdfToc" :disabled="pdfMode === 'zip'">Table of contents</el-checkbox>
                        </el-form-item>
                        <el-form-item label="Attachments">
                            <el-radio-group v-model="pdfAttachments">
                                <el-radio value="list">List names and sizes</el-radio>
                                <el-radio value="embed">Embed the files in the PDF</el-radio>
                                <el-radio value="none">Leave out</el-radio>
                            </el-radio-group>
                        </el-form-item>
                        <div class="export-hint">HTML messages are shown as plain text; scripts, images and links are never included.</div>
                    </template>
                    <template v-if="format === 'pst'">
                        <el-form-item label="Maximum size of one PST file (MB)">
                            <el-input-number v-model="pstMaxMb" :min="50" :max="40000" :step="500" />
                        </el-form-item>
                        <div class="export-hint">The folder structure is kept. Larger exports are split into several PST files delivered as a ZIP. Categories are not written to the PST.</div>
                    </template>
                    <div v-if="!isTabular && format !== 'pdf' && format !== 'pst'" class="export-hint">No options for this format.</div>
                    <el-form-item label="Save these settings as a template (optional)" class="export-template">
                        <el-input v-model="templateName" placeholder="Template name" style="max-width: 18rem" />
                        <el-checkbox v-if="isAdministrator" v-model="templateGlobal" class="export-inline">Global</el-checkbox>
                        <el-button class="export-inline" :disabled="!templateName" @click="saveTemplate">Save template</el-button>
                    </el-form-item>
                </el-form>
            </div>

            <!-- 5: summary -->
            <div v-else-if="step === 4">
                <el-descriptions :column="1" border size="small" id="export-summary">
                    <el-descriptions-item label="Format">{{ format.toUpperCase() }}</el-descriptions-item>
                    <el-descriptions-item label="Scope">{{ scopeLabel }}</el-descriptions-item>
                    <el-descriptions-item label="Dates">{{ dateRange ? `${fmt(dateRange[0])} to ${fmt(dateRange[1])}` : "any" }}</el-descriptions-item>
                    <el-descriptions-item v-if="format === 'pdf'" label="PDF">{{ pdfMode === "zip" ? "one PDF per message (ZIP)" : "one combined PDF" }}, {{ orientation }}, attachments: {{ pdfAttachments }}</el-descriptions-item>
                    <el-descriptions-item v-if="isTabular" label="Columns">{{ chosen.length }}: {{ chosenLabels }}</el-descriptions-item>
                    <el-descriptions-item label="Messages">{{ mode === "selected" ? selectedIds.length : "counted when the export starts" }}</el-descriptions-item>
                    <el-descriptions-item label="Size">known when the export finishes</el-descriptions-item>
                </el-descriptions>
            </div>

            <!-- 6: run -->
            <div v-else>
                <div v-if="job">
                    <el-progress :percentage="job.progressPercent" :status="progressStatus" id="export-progress" />
                    <div id="export-status" class="export-status">
                        {{ job.status }}: {{ job.processedCount }} of {{ job.totalCount }} messages, {{ job.errorCount }} error(s)
                    </div>
                    <ul v-if="job.messages.length" class="export-messages"><li v-for="(m, i) in job.messages" :key="i">{{ m }}</li></ul>
                    <div v-if="job.canDownload" class="export-hint">File: {{ job.fileName }} ({{ job.fileSize }} bytes). It is kept on the server until {{ job.expiresAt ? new Date(job.expiresAt).toLocaleString() : "it expires" }}.</div>
                </div>
            </div>
        </div>

        <template #footer>
            <el-button v-if="step > 0 && step < 5" @click="step--">Back</el-button>
            <el-button v-if="step < 4" type="primary" :disabled="!canNext" @click="step++">Next</el-button>
            <el-button v-if="step === 4" id="export-start" type="primary" :loading="starting" :disabled="!canNext" @click="start">Start export</el-button>
            <el-button v-if="step === 5 && job && (job.status === 'Queued' || job.status === 'Running')" id="export-cancel" @click="cancel">Cancel export</el-button>
            <el-button v-if="step === 5 && job && job.canDownload" id="export-download" type="primary" @click="download">Download</el-button>
            <el-button @click="visible = false">Close</el-button>
        </template>
    </el-dialog>
</template>

<script lang="ts">
    import { defineComponent, PropType } from "vue";
    import ExportsController, { ExportJob, ExportOptionsInfo, ExportRequest, ExportTemplate } from "@/ApiClient/ExportsController";
    import AdminUsersController from "@/ApiClient/AdminUsersController";
    import { getErrorMessages } from "@/ApiClient/AccountController";
    import { getAccount } from "@/AccountState";
    import helplink from "@/components/helplink.vue";

    export default defineComponent({
        name: "ExportWizard",
        components: { helplink },
        props: {
            selectedIds: { type: Array as PropType<string[]>, default: () => [] },
            folder: { type: String, default: "" },
            searchTerms: { type: String, default: "" },
        },
        emits: ["closed"],
        data() {
            return {
                api: new ExportsController(),
                visible: true,
                step: 0,
                loading: false,
                starting: false,
                errors: [] as string[],
                info: null as ExportOptionsInfo | null,
                templates: [] as ExportTemplate[],
                templateId: "" as string | null,
                templateName: "",
                templateGlobal: false,
                isAdministrator: false,
                users: [] as { id: string; userName: string }[],
                targetUserId: "" as string | null,
                format: "csv",
                mode: "selected",
                dateRange: null as [Date, Date] | null,
                chosen: [] as string[],
                delimiter: "comma",
                bom: true,
                header: true,
                sheetPerFolder: false,
                pstMaxMb: 2000,
                pdfMode: "combined",
                orientation: "portrait",
                pdfHeaders: true,
                pdfMessageId: false,
                pdfFolder: true,
                pdfExportDate: true,
                pdfPageNumbers: true,
                pdfTitlePage: false,
                pdfToc: false,
                pdfAttachments: "list",
                job: null as ExportJob | null,
                timer: 0 as any,
            };
        },
        computed: {
            availableFormats(): string[] { return this.info?.formats ?? []; },
            isTabular(): boolean { return this.format === "csv" || this.format === "xlsx"; },
            canExportOthers(): boolean { return !!this.info?.permissions.includes("EXPORT_OTHER_USERS"); },
            orderedColumns(): { key: string; label: string }[] {
                const all = this.info?.columns ?? [];
                const chosen = this.chosen.map(k => all.find(c => c.key === k)).filter(c => !!c) as { key: string; label: string }[];
                return [...chosen, ...all.filter(c => !this.chosen.includes(c.key))];
            },
            chosenLabels(): string { return this.orderedColumns.filter(c => this.chosen.includes(c.key)).map(c => c.label).join(", "); },
            scopeLabel(): string {
                switch (this.mode) {
                    case "selected": return `${this.selectedIds.length} selected message(s)`;
                    case "folders": return `Folder ${this.folder}`;
                    case "folders-sub": return `Folder ${this.folder} with subfolders`;
                    case "search": return `Search results for "${this.searchTerms}"`;
                    default: return "All available messages";
                }
            },
            progressStatus(): string | undefined {
                if (!this.job) { return undefined; }
                return this.job.status === "Completed" ? "success" : (this.job.status === "Failed" || this.job.status === "Cancelled") ? "exception" : undefined;
            },
            canNext(): boolean {
                if (this.step === 0) { return !!this.format && this.availableFormats.includes(this.format); }
                if (this.step === 1) { return !!this.mode; }
                if (this.step === 2) { return !this.isTabular || this.chosen.length > 0; }
                return true;
            },
        },
        async mounted() {
            this.loading = true;
            try {
                this.info = await this.api.options();
                this.templates = await this.api.templates();
                this.format = this.availableFormats.includes("csv") ? "csv" : (this.availableFormats[0] ?? "");
                this.mode = this.selectedIds.length > 0 ? "selected" : (this.folder ? "folders" : "all");
                this.selectDefaults();
                const account = await getAccount();
                this.isAdministrator = account.isAdministrator;
                if (this.canExportOthers) {
                    this.users = (await new AdminUsersController().list()).map(u => ({ id: u.id, userName: u.userName }));
                }
            } catch (e) {
                this.errors = getErrorMessages(e, "Could not load export options.");
            } finally {
                this.loading = false;
            }
        },
        beforeUnmount() {
            clearInterval(this.timer);
        },
        methods: {
            fmt(d: Date): string { return new Date(d).toLocaleDateString(); },
            selectAll() { this.chosen = (this.info?.columns ?? []).map(c => c.key); },
            selectNone() { this.chosen = []; },
            selectDefaults() { this.chosen = (this.info?.columns ?? []).filter(c => c.isDefault).map(c => c.key); },
            toggle(key: string) { this.chosen = this.chosen.includes(key) ? this.chosen.filter(k => k !== key) : [...this.chosen, key]; },
            move(key: string, delta: number) {
                const i = this.chosen.indexOf(key);
                const j = i + delta;
                if (i < 0 || j < 0 || j >= this.chosen.length) { return; }
                const next = [...this.chosen];
                [next[i], next[j]] = [next[j], next[i]];
                this.chosen = next;
            },
            options(): Record<string, string> {
                const o: Record<string, string> = { header: String(this.header) };
                if (this.format === "csv") { o.delimiter = this.delimiter; o.bom = String(this.bom); }
                if (this.format === "xlsx") { o.sheetPerFolder = String(this.sheetPerFolder); }
                return o;
            },
            pdfOptions(): Record<string, string> {
                return {
                    pdfMode: this.pdfMode, orientation: this.orientation, headers: String(this.pdfHeaders), messageId: String(this.pdfMessageId), folder: String(this.pdfFolder),
                    exportDate: String(this.pdfExportDate), pageNumbers: String(this.pdfPageNumbers), titlePage: String(this.pdfTitlePage && this.pdfMode === "combined"),
                    toc: String(this.pdfToc && this.pdfMode === "combined"), attachments: this.pdfAttachments,
                };
            },
            applyTemplate(id: string | null) {
                const t = this.templates.find(x => x.id === id);
                if (!t) { return; }
                if (this.availableFormats.includes(t.format)) { this.format = t.format; }
                if (t.columns?.length) { this.chosen = t.columns; }
                const o = t.options ?? {};
                this.delimiter = o.delimiter ?? this.delimiter;
                this.bom = o.bom ? o.bom === "true" : this.bom;
                this.header = o.header ? o.header === "true" : this.header;
                this.sheetPerFolder = o.sheetPerFolder === "true";
                this.pdfMode = o.pdfMode ?? this.pdfMode;
                this.orientation = o.orientation ?? this.orientation;
                this.pdfAttachments = o.attachments ?? this.pdfAttachments;
            },
            buildRequest(): ExportRequest {
                const request: ExportRequest = {
                    format: this.format,
                    mode: this.mode === "folders-sub" ? "folders" : (this.mode as ExportRequest["mode"]),
                    columns: this.isTabular ? this.chosen : undefined,
                    options: this.isTabular ? this.options() : (this.format === "pdf" ? this.pdfOptions() : (this.format === "pst" ? { pstMaxSizeMb: String(this.pstMaxMb) } : undefined)),
                    dateFrom: this.dateRange ? new Date(this.dateRange[0]).toISOString() : null,
                    dateTo: this.dateRange ? new Date(new Date(this.dateRange[1]).getTime() + 86399999).toISOString() : null,
                    targetUserId: this.targetUserId || null,
                };
                if (this.mode === "selected") { request.messageIds = this.selectedIds; }
                if (this.mode === "folders" || this.mode === "folders-sub") { request.folders = [this.folder]; request.includeSubfolders = this.mode === "folders-sub"; }
                if (this.mode === "search") { request.searchTerms = this.searchTerms; }
                return request;
            },
            async saveTemplate() {
                this.errors = [];
                try {
                    const r = this.buildRequest();
                    const saved = await this.api.saveTemplate(null, {
                        name: this.templateName, format: this.format, isGlobal: this.templateGlobal, columns: r.columns ?? null, options: r.options ?? null,
                        folders: r.folders ?? null, includeSubfolders: !!r.includeSubfolders, searchTerms: r.searchTerms ?? null,
                    });
                    this.templates = await this.api.templates();
                    this.templateId = saved.id;
                    this.templateName = "";
                } catch (e) {
                    this.errors = getErrorMessages(e, "Saving the template failed.");
                }
            },
            async start() {
                this.starting = true;
                this.errors = [];
                try {
                    this.job = await this.api.create(this.buildRequest());
                    this.step = 5;
                    this.timer = setInterval(this.poll, 1000);
                } catch (e) {
                    this.errors = getErrorMessages(e, "The export could not be started.");
                } finally {
                    this.starting = false;
                }
            },
            async poll() {
                if (!this.job) { return; }
                try {
                    this.job = await this.api.get(this.job.id);
                    if (!["Queued", "Running"].includes(this.job.status)) { clearInterval(this.timer); }
                } catch (e) {
                    clearInterval(this.timer);
                    this.errors = getErrorMessages(e, "Lost contact with the export job.");
                }
            },
            async cancel() {
                if (!this.job) { return; }
                try { this.job = await this.api.cancelOrDelete(this.job.id); } catch (e) { this.errors = getErrorMessages(e, "Cancelling failed."); }
            },
            download() {
                if (this.job) { window.location.href = this.api.downloadUrl(this.job.id); }
            },
            onClosed() { this.$emit("closed"); },
        },
    });
</script>

<style scoped>
    .export-steps { margin-bottom: 12px; }
    .export-alert { margin-bottom: 8px; }
    .export-body { min-height: 240px; }
    .export-hint { margin-top: 12px; color: var(--el-text-color-secondary); font-size: 0.9em; }
    .export-vertical { display: flex; flex-direction: column; align-items: flex-start; gap: 6px; }
    .export-form { margin-top: 12px; }
    .export-fields { display: grid; grid-template-columns: 1fr 1fr; gap: 2px 16px; max-height: 280px; overflow: auto; }
    .export-field { display: flex; align-items: center; justify-content: space-between; }
    .export-fields-actions { margin-bottom: 8px; }
    .export-inline { margin-left: 12px; }
    .export-status { margin: 8px 0; }
    .export-messages { color: var(--el-color-warning); font-size: 0.9em; }
    .export-template { margin-top: 12px; }
    .export-steps :deep(.el-step__title) { white-space: nowrap; }
</style>
