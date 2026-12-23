<template>
    <div class="serverlog fill vfillpanel">
        <div class="toolbar">
            <el-button size="small" @click="clearLogs">Clear</el-button>
            <el-button size="small" @click="refresh">Refresh</el-button>
            <el-button size="small" tag="a" href="api/admin/csp-reports" download="csp-reports.log" title="Content-Security-Policy violations reported by browsers (administrators only)">Download CSP reports</el-button>
            <el-checkbox v-model="autoScroll" size="small" style="margin-left: 10px;">Auto-scroll</el-checkbox>
            
            <el-divider direction="vertical" />
            
            <el-select v-model="selectedLevel" placeholder="All Levels" size="small" clearable @change="applyFilters" style="width: 150px;">
                <el-option label="All Levels" :value="null" />
                <el-option v-for="level in availableLevels" :key="level" :label="level" :value="level" />
            </el-select>
            
            <el-select v-model="selectedSource" placeholder="All Sources" size="small" clearable @change="applyFilters" style="width: 200px; margin-left: 10px;">
                <el-option label="All Sources" :value="null" />
                <el-option v-for="source in availableSources" :key="source" :label="source" :value="source" />
            </el-select>
            
            <el-input-number v-model="days" :min="1" :max="31" size="small" controls-position="right"
                :disabled="!!dateRange" style="width: 110px; margin-left: 10px;" @change="onTimeChange" title="Show entries from the last N days" />
            <span class="days-label">days</span>

            <el-date-picker v-model="dateRange" type="datetimerange" size="small" range-separator="–"
                start-placeholder="From" end-placeholder="To" clearable style="margin-left: 10px;" @change="onTimeChange" />

            <el-input 
                v-model="searchText" 
                placeholder="Search logs..." 
                size="small" 
                clearable 
                @input="onSearchInput"
                style="width: 250px; margin-left: 10px;">
                <template #prefix>
                    <el-icon><search /></el-icon>
                </template>
            </el-input>
            <helplink article="server-log" />
        </div>

        <div v-loading.body="loading" class="vfillpanel fill">
            <el-alert v-if="error" type="error">
                {{error.message}}
                <el-button v-on:click="refresh">Retry</el-button>
            </el-alert>

            <div class="log-container fill">
                <pre ref="logContent" class="log-content">{{ displayedLogs }}</pre>
            </div>
        </div>
    </div>
</template>

<script lang="ts">
    import { Component, Vue, Prop, toNative } from "vue-facing-decorator";
    import ServerLogController from "../ApiClient/ServerLogController";
    import LogEntry from "../ApiClient/LogEntry";
    import HubConnectionManager from "@/HubConnectionManager";
    import { Watch } from "vue-facing-decorator";

    @Component({
        components: {}
    })
    class ServerLog extends Vue {
        @Prop({})
        connection: HubConnectionManager | null = null;

        logEntries: LogEntry[] = [];
        allLogEntries: LogEntry[] = []; // Store all entries for client-side filtering
        availableLevels: string[] = [];
        availableSources: string[] = [];
        selectedLevel: string | null = null;
        selectedSource: string | null = null;
        searchText: string = "";
        error: Error | null = null;
        loading = false;
        autoScroll = true;
        searchDebounceTimer: number | null = null;
        maxLogEntries = 10000; // Match server-side buffer size
        days = 1; // default period: last 24 hours
        dateRange: [Date, Date] | null = null; // explicit range overrides 'days'
        suppressRouteUpdate = false;

        get displayedLogs(): string {
            return this.logEntries.map(e => e.formattedMessage).join("");
        }

        // Client-side filtering method
        filterLogEntries(): LogEntry[] {
            const searchLower = this.searchText ? this.searchText.toLowerCase() : null;
            
            const t0 = this.dateRange ? this.dateRange[0].getTime() : Date.now() - this.days * 86400000;
            const t1 = this.dateRange ? this.dateRange[1].getTime() : Infinity;

            return this.allLogEntries.filter(e => {
                const t = new Date(e.timestamp).getTime();
                if (t < t0 || t > t1) {
                    return false;
                }

                // Filter by level
                if (this.selectedLevel && e.level !== this.selectedLevel) {
                    return false;
                }
                
                // Filter by source
                if (this.selectedSource && e.source !== this.selectedSource) {
                    return false;
                }
                
                // Filter by search text
                if (searchLower) {
                    const matchesMessage = e.message.toLowerCase().includes(searchLower);
                    const matchesException = e.exception && e.exception.toLowerCase().includes(searchLower);
                    if (!matchesMessage && !matchesException) {
                        return false;
                    }
                }
                
                return true;
            });
        }

        async mounted() {
            // Load filters from URL query parameters
            const query = this.$route.query;
            if (query.level) {
                this.selectedLevel = query.level as string;
            }
            if (query.source) {
                this.selectedSource = query.source as string;
            }
            if (query.search) {
                this.searchText = query.search as string;
            }
            const storedDays = parseInt((query.days as string) ?? localStorage.getItem("serverlog.days") ?? "", 10);
            if (storedDays >= 1 && storedDays <= 31) {
                this.days = storedDays;
            }
            if (query.from && query.to) {
                const f = new Date(query.from as string), t = new Date(query.to as string);
                if (!isNaN(f.getTime()) && !isNaN(t.getTime())) {
                    this.dateRange = [f, t];
                }
            }
            
            await this.refresh();

            if (this.connection) {
                this.connection.on("serverlogreceived", this.onServerLogReceived.bind(this));
            }
        }

        beforeUnmount() {
            if (this.connection) {
                this.connection._connection.off("serverlogreceived", this.onServerLogReceived);
            }
        }

        onServerLogReceived(logEntry: LogEntry) {
            // Add new entry to the full collection
            this.allLogEntries.push(logEntry);
            
            // Trim buffer if it exceeds max size (match server behavior)
            if (this.allLogEntries.length > this.maxLogEntries) {
                this.allLogEntries.shift(); // Remove oldest entry
            }
            
            // Update available sources and levels if needed
            if (!this.availableSources.includes(logEntry.source)) {
                this.availableSources.push(logEntry.source);
                this.availableSources.sort();
            }
            if (!this.availableLevels.includes(logEntry.level)) {
                this.availableLevels.push(logEntry.level);
                this.availableLevels.sort();
            }
            
            // Apply client-side filtering to update displayed entries
            this.logEntries = this.filterLogEntries();
            
            if (this.autoScroll) {
                this.$nextTick(() => {
                    this.scrollToBottom();
                });
            }
        }

        scrollToBottom() {
            const logContent = this.$refs.logContent as HTMLElement;
            if (logContent) {
                logContent.scrollTop = logContent.scrollHeight;
            }
        }

        onTimeChange() {
            if (!this.days || this.days < 1) {
                this.days = 1;
            }
            localStorage.setItem("serverlog.days", String(this.days));
            this.logEntries = this.filterLogEntries();
            this.updateRouteQuery();
            if (this.autoScroll) {
                this.$nextTick(() => this.scrollToBottom());
            }
        }

        onSearchInput() {
            // Debounce search input
            if (this.searchDebounceTimer) {
                clearTimeout(this.searchDebounceTimer);
            }
            this.searchDebounceTimer = window.setTimeout(() => {
                // Apply client-side filtering
                this.logEntries = this.filterLogEntries();
                
                // Update URL with search parameter
                this.updateRouteQuery();
                
                if (this.autoScroll) {
                    this.$nextTick(() => {
                        this.scrollToBottom();
                    });
                }
            }, 300);
        }

        async applyFilters() {
            // Apply client-side filtering without making API calls
            this.logEntries = this.filterLogEntries();
            
            // Update URL with filter parameters
            this.updateRouteQuery();
            
            if (this.autoScroll) {
                this.$nextTick(() => {
                    this.scrollToBottom();
                });
            }
        }

        updateRouteQuery() {
            if (this.suppressRouteUpdate) return;
            
            const query: any = {};
            if (this.selectedLevel) {
                query.level = this.selectedLevel;
            }
            if (this.selectedSource) {
                query.source = this.selectedSource;
            }
            if (this.searchText) {
                query.search = this.searchText;
            }
            if (this.dateRange) {
                query.from = this.dateRange[0].toISOString();
                query.to = this.dateRange[1].toISOString();
            } else if (this.days !== 1) {
                query.days = String(this.days);
            }
            
            // Only update if query has changed
            const currentQuery = this.$route.query;
            if (JSON.stringify(currentQuery) !== JSON.stringify(query)) {
                this.$router.replace({ path: '/serverlog', query });
            }
        }

        @Watch("$route")
        onRouteChanged() {
            // Update filters when route query changes (e.g., browser back/forward)
            if (this.$route.path === '/serverlog') {
                this.suppressRouteUpdate = true;
                
                const query = this.$route.query;
                this.selectedLevel = (query.level as string) ?? null;
                this.selectedSource = (query.source as string) ?? null;
                this.searchText = (query.search as string) ?? "";
                const qd = parseInt((query.days as string) ?? "", 10);
                this.days = qd >= 1 && qd <= 31 ? qd : this.days;
                this.dateRange = query.from && query.to ? [new Date(query.from as string), new Date(query.to as string)] : null;
                
                // Apply filters
                this.logEntries = this.filterLogEntries();
                
                this.suppressRouteUpdate = false;
            }
        }

        async refresh() {
            this.error = null;
            this.loading = true;

            try {
                // Load available filter options and all entries
                const [levels, sources, entries] = await Promise.all([
                    new ServerLogController().getServerLogLevels(),
                    new ServerLogController().getServerLogSources(),
                    new ServerLogController().getServerLogEntries()
                ]);
                
                this.availableLevels = levels;
                this.availableSources = sources;
                this.allLogEntries = entries;
                
                // Apply client-side filtering
                this.logEntries = this.filterLogEntries();
                
                if (this.autoScroll) {
                    this.$nextTick(() => {
                        this.scrollToBottom();
                    });
                }
            } catch (e: any) {
                this.error = e;
            } finally {
                this.loading = false;
            }
        }

        async clearLogs() {
            this.error = null;
            this.loading = true;

            try {
                await new ServerLogController().clearServerLog();
                this.allLogEntries = [];
                this.logEntries = [];
                this.availableLevels = [];
                this.availableSources = [];
                this.selectedLevel = null;
                this.selectedSource = null;
                this.searchText = "";
            } catch (e: any) {
                this.error = e;
            } finally {
                this.loading = false;
            }
        }
    }

    export default toNative(ServerLog);
</script>

<style scoped>
    .serverlog {
        display: flex;
        flex-direction: column;
    }

    .serverlog .toolbar {
        padding: 10px;
        border-bottom: 1px solid var(--el-border-color);
        background-color: var(--el-bg-color);
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 5px;
    }

    .serverlog .days-label {
        font-size: 12px;
        margin-left: 4px;
    }

    .serverlog .log-container {
        overflow: auto;
        flex: 1;
        background-color: var(--el-bg-color);
    }

    .serverlog .log-content {
        margin: 0;
        padding: 10px;
        font-family: 'Courier New', Courier, monospace;
        font-size: 12px;
        white-space: pre-wrap;
        word-wrap: break-word;
        overflow-x: auto;
        min-height: 100%;
    }
</style>
