import axios from "axios";

/** Raport z /api/admin/diagnostics (etap 14, ADR-034). */
export interface RetentionRunResult {
    startedAt: string;
    finishedAt: string;
    trigger: string;
    messagesDeletedByAge: number;
    messagesDeletedByStorage: number;
    messagesDeletedByCountLimit: number;
    auditEventsDeleted: number;
    storageBytes: number;
    storageLimitBytes: number | null;
    storageOverLimit: boolean;
    error: string | null;
    succeeded: boolean;
}

export interface DiagnosticsReport {
    generatedAt: string;
    application: {
        version: string; informationalVersion: string; startedAt: string; uptimeSeconds: number; framework: string;
        operatingSystem: string; processArchitecture: string; workingSetBytes: number;
        smtpRunning: boolean; imapRunning: boolean; pop3Running: boolean;
    };
    database: { location: string; inMemory: boolean; fileSizeBytes: number | null; walSizeBytes: number | null; lastMigration: string | null; pendingMigrations: number };
    data: {
        messages: number; mailboxes: number; messageStorageBytes: number; oldestMessage: string | null; newestMessage: string | null;
        sessions: number; users: number; enabledUsers: number; lockedOutUsers: number; administrators: number; accessRules: number;
    };
    retention: {
        numberOfMessagesToKeep: number; numberOfSessionsToKeep: number; messageRetentionDays: number; messageRetentionMaxStorageMb: number;
        overflowAction: string; auditRetentionDays: number; checkIntervalMinutes: number; nextRunAt: string | null;
        pendingCountLimitDeletions: number; lastRun: RetentionRunResult | null;
    };
    audit: { events: number; oldestEvent: string | null; newestEvent: string | null; failedLoginsLast24h: number; writeFailuresSinceStart: number; lastWriteFailureAt: string | null };
    fileLog: {
        enabled: boolean; format: string; directory: string | null; files: number; sizeBytes: number; lastWriteAt: string | null;
        eventsWritten: number; eventsDropped: number; error: string | null;
    } | null;
    listeners: { name: string; protocol: string; endpoint: string; tlsMode: string; status: string; lastError: string | null }[];
    relay: { enabled: boolean; externalDeliveryAllowed: boolean };
    warnings: string[];
}

export interface IntegrityCheckResult {
    ok: boolean;
    messages: string[];
    durationMs: number;
}

export default class DiagnosticsController {
    private readonly url = "api/admin/diagnostics";

    public async get(): Promise<DiagnosticsReport> {
        return (await axios.get(this.url)).data as DiagnosticsReport;
    }

    public async integrityCheck(): Promise<IntegrityCheckResult> {
        return (await axios.post(`${this.url}/integrity-check`)).data as IntegrityCheckResult;
    }

    public async runRetention(): Promise<RetentionRunResult> {
        return (await axios.post(`${this.url}/retention/run`)).data as RetentionRunResult;
    }
}
