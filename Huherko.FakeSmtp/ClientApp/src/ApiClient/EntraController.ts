import axios from "axios";

export interface EntraTenantChoice {
    id: string;
    name: string;
}

export interface EntraStatus {
    /** True when at least one tenant is enabled. */
    enabled: boolean;
    localLoginEnabled: boolean;
    /** Enabled tenants: the login page shows one button per tenant (ADR-072). */
    tenants: EntraTenantChoice[];
}

/** Settings shared by all tenants. */
export interface EntraSettings {
    isEnabled: boolean;
    localLoginEnabled: boolean;
    tenantCount: number;
    callbackPath: string;
}

export interface EntraTenant {
    id: string;
    name: string;
    tenantId: string;
    clientId: string;
    scopes: string;
    redirectUri: string | null;
    isEnabled: boolean;
    clientSecretConfigured: boolean;
    linkedAccounts: number;
}

export interface EntraTenantInput {
    name: string;
    tenantId: string;
    clientId: string;
    scopes: string;
    redirectUri: string | null;
    isEnabled: boolean;
}

/** ADR-100: automatic setup of the application at Microsoft. */
export interface EntraSetupInfo {
    codeSignInAvailable: boolean;
    redirectUri: string | null;
}

export interface EntraSetupStarted {
    id: string;
    userCode: string;
    verificationUri: string;
    expiresIn: number;
    interval: number;
}

export interface EntraSetupProgress {
    completed: boolean;
    tenant: EntraTenant | null;
    consentUrl: string | null;
}

export interface EntraLink {
    userId: string;
    userName: string;
    tenantId: string;
    tenantName: string | null;
    objectId: string | null;
    expectedUpn: string | null;
    isPending: boolean;
    createdAt: string;
    linkedAt: string | null;
    lastLoginAt: string | null;
}

/** Client of /api/account/entra (public status) and /api/admin/entra (administrators only), ADR-063 and ADR-072 (many tenants). */
export default class EntraController {
    public async status(): Promise<EntraStatus> {
        return (await axios.get(`api/account/entra/status`)).data as EntraStatus;
    }

    public async getSettings(): Promise<EntraSettings> {
        return (await axios.get(`api/admin/entra/settings`)).data as EntraSettings;
    }

    public async putSettings(localLoginEnabled: boolean): Promise<EntraSettings> {
        return (await axios.put(`api/admin/entra/settings`, { localLoginEnabled })).data as EntraSettings;
    }

    public async tenants(): Promise<EntraTenant[]> {
        return (await axios.get(`api/admin/entra/tenants`)).data as EntraTenant[];
    }

    public async createTenant(t: EntraTenantInput): Promise<EntraTenant> {
        return (await axios.post(`api/admin/entra/tenants`, t)).data as EntraTenant;
    }

    public async updateTenant(id: string, t: EntraTenantInput): Promise<EntraTenant> {
        return (await axios.put(`api/admin/entra/tenants/${id}`, t)).data as EntraTenant;
    }

    public async deleteTenant(id: string): Promise<void> {
        await axios.delete(`api/admin/entra/tenants/${id}`);
    }

    public async test(id: string): Promise<{ succeeded: boolean; message: string }> {
        return (await axios.post(`api/admin/entra/tenants/${id}/test`)).data;
    }

    public async setupInfo(): Promise<EntraSetupInfo> {
        return (await axios.get(`api/admin/entra/setup`)).data as EntraSetupInfo;
    }

    public async startSetup(name: string | null, redirectUri: string): Promise<EntraSetupStarted> {
        return (await axios.post(`api/admin/entra/setup`, { name, redirectUri })).data as EntraSetupStarted;
    }

    public async setupProgress(id: string): Promise<EntraSetupProgress> {
        return (await axios.post(`api/admin/entra/setup/${id}/progress`)).data as EntraSetupProgress;
    }

    public async cancelSetup(id: string): Promise<void> {
        await axios.delete(`api/admin/entra/setup/${id}`);
    }

    public async links(): Promise<EntraLink[]> {
        return (await axios.get(`api/admin/entra/links`)).data as EntraLink[];
    }

    public async putLink(userId: string, tenantId: string | null, expectedUpn: string | null, objectId: string | null): Promise<EntraLink> {
        return (await axios.put(`api/admin/entra/links/${userId}`, { tenantId, expectedUpn, objectId })).data as EntraLink;
    }

    public async deleteLink(userId: string): Promise<void> {
        await axios.delete(`api/admin/entra/links/${userId}`);
    }
}
