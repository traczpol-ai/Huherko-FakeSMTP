import axios from "axios";

/** Wpis logu odczytów wiadomości z /api/admin/message-reads (ADR-088). Tylko metadane, nigdy treść. */
export interface MessageReadEvent {
    id: number;
    timestamp: string;
    actorUserId: string | null;
    actorName: string | null;
    channel: string | null;
    sourceIp: string | null;
    kind: "view" | "list" | "fetch" | "export";
    adminOnly: boolean;
    messageCount: number;
    messageId: string | null;
    mailbox: string | null;
    folder: string | null;
    receivedDate: string | null;
    fromAddress: string | null;
    subject: string | null;
    details: Record<string, unknown> | null;
    recipients: string | null;
}

export interface MessageReadLogPage {
    items: MessageReadEvent[];
    total: number;
    page: number;
    pageSize: number;
}

export interface MessageReadLogFilterOptions {
    kinds: string[];
    channels: string[];
}

export interface MessageReadLogQuery {
    from?: string | null;
    to?: string | null;
    actor?: string | null;
    kind?: string | null;
    channel?: string | null;
    sourceIp?: string | null;
    adminOnly?: boolean | null;
    mailbox?: string | null;
    folder?: string | null;
    messageId?: string | null;
    text?: string | null;
    recipient?: string | null;
    page?: number;
    pageSize?: number;
}

function clean(query: MessageReadLogQuery): Record<string, string | number | boolean> {
    const result: Record<string, string | number | boolean> = {};
    for (const [key, value] of Object.entries(query)) {
        if (value !== null && value !== undefined && value !== "") {
            result[key] = value as string | number | boolean;
        }
    }
    return result;
}

export default class MessageReadLogController {
    private readonly url = "api/admin/message-reads";

    public async search(query: MessageReadLogQuery): Promise<MessageReadLogPage> {
        return (await axios.get(this.url, { params: clean(query) })).data as MessageReadLogPage;
    }

    public async filters(): Promise<MessageReadLogFilterOptions> {
        return (await axios.get(`${this.url}/filters`)).data as MessageReadLogFilterOptions;
    }

    /** Adres eksportu CSV z bieżącymi filtrami (pobierany przez przeglądarkę z cookie sesji). */
    public exportUrl(query: MessageReadLogQuery): string {
        const params = new URLSearchParams();
        for (const [key, value] of Object.entries(clean({ ...query, page: undefined, pageSize: undefined }))) {
            params.append(key, String(value));
        }
        const qs = params.toString();
        return `${this.url}/export${qs ? "?" + qs : ""}`;
    }
}
