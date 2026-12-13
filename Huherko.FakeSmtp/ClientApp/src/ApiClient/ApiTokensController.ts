import axios from "axios";

/** Token API (O2, ADR-042). Pełny token jest tylko w odpowiedzi na utworzenie. */
export interface ApiToken {
    id: string;
    name: string;
    display: string;
    /** First and last three characters of the token (e.g. "fak…x9Q"); null for tokens created before ADR-076. */
    hint: string | null;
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

/** Token in the administrator's overview of all accounts (ADR-076). Never contains the token value. */
export interface AdminApiToken extends ApiToken {
    userId: string;
    userName: string;
}

export interface ApiTokenSettings {
    tokenLength: number;
    defaultExpiryDays: number;
    maxExpiryDays: number;
    minTokenLength: number;
    maxTokenLength: number;
    hardMaxExpiryDays: number;
}

/** Limits set by the administrator, for the create form of a user. */
export async function getTokenLimits(): Promise<ApiTokenSettings> {
    return (await axios.get("api/account/tokens/settings")).data as ApiTokenSettings;
}

/** Administrator: all tokens of all accounts and the length/lifetime settings. */
export class AdminApiTokensController {
    public async listAll(): Promise<AdminApiToken[]> {
        return (await axios.get("api/admin/api-tokens")).data as AdminApiToken[];
    }

    public async getSettings(): Promise<ApiTokenSettings> {
        return (await axios.get("api/admin/api-tokens/settings")).data as ApiTokenSettings;
    }

    public async putSettings(s: Pick<ApiTokenSettings, "tokenLength" | "defaultExpiryDays" | "maxExpiryDays">): Promise<ApiTokenSettings> {
        return (await axios.put("api/admin/api-tokens/settings", s)).data as ApiTokenSettings;
    }

    public async revoke(userId: string, tokenId: string): Promise<void> {
        await axios.delete(`api/admin/users/${encodeURIComponent(userId)}/tokens/${encodeURIComponent(tokenId)}`);
    }

    /** Reset: revokes every active token of the account; returns how many. */
    public async revokeAll(userId: string): Promise<number> {
        return ((await axios.delete(`api/admin/users/${encodeURIComponent(userId)}/tokens`)).data as { revoked: number }).revoked;
    }
}
