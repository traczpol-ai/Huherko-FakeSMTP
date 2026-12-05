import axios from "axios";

/** Listener z /api/admin/listeners (etap 11, ADR-030/031). */
export interface ListenerState {
    id: string;
    name: string;
    protocol: "SMTP" | "IMAP" | "POP3";
    bindAddress: string | null;
    port: number;
    tlsMode: string;
    enabled: boolean;
    isDefault: boolean;
    managedBySettings: boolean;
    version: number;
    status: "Running" | "Stopped" | "Disabled" | "Failed";
    lastError: string | null;
    statusChangedAt: string | null;
    listeningEndpoints: string[];
}

export interface ListenerInput {
    name: string;
    protocol: string;
    bindAddress: string;
    port: number | null;
    enabled: boolean;
    tlsMode: string;
    expectedVersion?: number;
}

/** Błąd API listenerów rozłożony na komunikat ogólny i błędy pól. */
export interface ListenerApiError {
    message: string;
    fieldErrors: Record<string, string>;
    rolledBack: boolean | null;
    code: string | null;
}

export function toListenerError(e: any, fallback: string): ListenerApiError {
    const data = e?.response?.data;
    const fieldErrors: Record<string, string> = {};
    if (data?.errors && typeof data.errors === "object" && !Array.isArray(data.errors)) {
        for (const [key, value] of Object.entries(data.errors)) {
            const field = key.charAt(0).toLowerCase() + key.slice(1);
            fieldErrors[field] = Array.isArray(value) ? (value as any[]).join(" ") : String(value);
        }
    }
    const message = Object.keys(fieldErrors).length > 0
        ? (data?.title ?? fallback)
        : (data?.detail || data?.title || fallback);
    return {
        message,
        fieldErrors,
        rolledBack: typeof data?.rolledBack === "boolean" ? data.rolledBack : null,
        code: data?.code ?? null,
    };
}

export default class ListenersController {
    private readonly url = "api/admin/listeners";

    public async list(): Promise<ListenerState[]> {
        return (await axios.get(this.url)).data as ListenerState[];
    }

    public async create(input: ListenerInput): Promise<ListenerState> {
        return (await axios.post(this.url, input)).data as ListenerState;
    }

    public async update(id: string, input: ListenerInput): Promise<ListenerState> {
        return (await axios.put(`${this.url}/${encodeURIComponent(id)}`, input)).data as ListenerState;
    }

    public async delete(id: string, expectedVersion: number): Promise<void> {
        await axios.delete(`${this.url}/${encodeURIComponent(id)}`, { params: { expectedVersion } });
    }

    public async validate(input: ListenerInput, id?: string): Promise<ListenerState> {
        return (await axios.post(`${this.url}/validate`, input, { params: id ? { id } : {} })).data as ListenerState;
    }
}

/** Wartość reguły SMTP_LISTENER dla listenera: sam port przy wildcard, inaczej adres:port. */
export function listenerRuleValue(l: ListenerState): string | null {
    const endpoint = l.listeningEndpoints[0];
    const port = l.port > 0 ? l.port : (endpoint ? Number(endpoint.substring(endpoint.lastIndexOf(":") + 1)) : 0);
    if (!port) {
        return null;
    }
    const address = l.bindAddress ?? "";
    if (address === "" || address === "0.0.0.0" || address === "::") {
        return String(port);
    }
    return address.includes(":") ? `[${address}]:${port}` : `${address}:${port}`;
}
