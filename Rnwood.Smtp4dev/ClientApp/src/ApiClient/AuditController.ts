import axios from "axios";

/** Wpis audit logu z /api/admin/audit (etap 14, ADR-033). */
export interface AuditEvent {
    id: number;
    timestamp: string;
    category: string;
    action: string;
    outcome: "Success" | "Failure" | "Denied";
    actorUserId: string | null;
    actorName: string | null;
    channel: string | null;
    sourceIp: string | null;
    targetType: string | null;
    targetId: string | null;
    targetName: string | null;
    details: Record<string, unknown> | null;
}

export interface AuditPage {
    items: AuditEvent[];
    total: number;
    page: number;
    pageSize: number;
}

export interface AuditFilterOptions {
    categories: string[];
    actions: string[];
    outcomes: string[];
    channels: string[];
}

export interface AuditQuery {
    from?: string | null;
    to?: string | null;
    category?: string | null;
    action?: string | null;
    outcome?: string | null;
    actor?: string | null;
    target?: string | null;
    sourceIp?: string | null;
    channel?: string | null;
    page?: number;
    pageSize?: number;
}

function clean(query: AuditQuery): Record<string, string | number> {
    const result: Record<string, string | number> = {};
    for (const [key, value] of Object.entries(query)) {
        if (value !== null && value !== undefined && value !== "") {
            result[key] = value as string | number;
        }
    }
    return result;
}

export default class AuditController {
    private readonly url = "api/admin/audit";

    public async search(query: AuditQuery): Promise<AuditPage> {
        return (await axios.get(this.url, { params: clean(query) })).data as AuditPage;
    }

    public async filters(): Promise<AuditFilterOptions> {
        return (await axios.get(`${this.url}/filters`)).data as AuditFilterOptions;
    }

    /** Adres eksportu CSV z bieżącymi filtrami (pobierany przez przeglądarkę z cookie sesji). */
    public exportUrl(query: AuditQuery): string {
        const params = new URLSearchParams();
        for (const [key, value] of Object.entries(clean({ ...query, page: undefined, pageSize: undefined }))) {
            params.append(key, String(value));
        }
        const qs = params.toString();
        return `${this.url}/export${qs ? "?" + qs : ""}`;
    }
}
