import axios from "axios";

/** Token API (O2, ADR-042). Pełny token jest tylko w odpowiedzi na utworzenie. */
export interface ApiToken {
    id: string;
    name: string;
    display: string;
    createdAt: string;
    expiresAt: string | null;
    lastUsedAt: string | null;
    revokedAt: string | null;
    status: "active" | "expired" | "revoked";
}

export interface CreatedApiToken {
    token: ApiToken;
    value: string;
}

/** Własne tokeny (userId = null) albo tokeny wskazanego konta w panelu administratora. */
export default class ApiTokensController {
    private readonly baseUrl: string;

    constructor(userId: string | null = null) {
        this.baseUrl = userId ? `api/admin/users/${encodeURIComponent(userId)}/tokens` : "api/account/tokens";
    }

    public async list(): Promise<ApiToken[]> {
        return (await axios.get(this.baseUrl)).data as ApiToken[];
    }

    public async create(name: string, expiresInDays: number): Promise<CreatedApiToken> {
        return (await axios.post(this.baseUrl, { name, expiresInDays })).data as CreatedApiToken;
    }

    public async revoke(id: string): Promise<void> {
        await axios.delete(`${this.baseUrl}/${encodeURIComponent(id)}`);
    }
}
