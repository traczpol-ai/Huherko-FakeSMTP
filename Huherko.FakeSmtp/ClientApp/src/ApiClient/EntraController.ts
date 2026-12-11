import axios from "axios";

export interface EntraStatus {
    enabled: boolean;
    localLoginEnabled: boolean;
}

export interface EntraSettings {
    isEnabled: boolean;
    tenantId: string | null;
    clientId: string | null;
    scopes: string;
    redirectUri: string | null;
    localLoginEnabled: boolean;
    clientSecretConfigured: boolean;
    callbackPath: string;
}

export interface EntraLink {
    userId: string;
    userName: string;
    tenantId: string;
    objectId: string | null;
    expectedUpn: string | null;
    isPending: boolean;
    createdAt: string;
    linkedAt: string | null;
    lastLoginAt: string | null;
}

/** Client of /api/account/entra (public status) and /api/admin/entra (administrators only), ADR-063. */
export default class EntraController {
    public async status(): Promise<EntraStatus> {
        return (await axios.get(`api/account/entra/status`)).data as EntraStatus;
    }

    public async getSettings(): Promise<EntraSettings> {
        return (await axios.get(`api/admin/entra/settings`)).data as EntraSettings;
    }

    public async putSettings(s: Partial<EntraSettings>): Promise<EntraSettings> {
        return (await axios.put(`api/admin/entra/settings`, s)).data as EntraSettings;
    }

    public async test(): Promise<{ succeeded: boolean; message: string }> {
        return (await axios.post(`api/admin/entra/test`)).data;
    }

    public async links(): Promise<EntraLink[]> {
        return (await axios.get(`api/admin/entra/links`)).data as EntraLink[];
    }

    public async putLink(userId: string, expectedUpn: string | null, objectId: string | null): Promise<EntraLink> {
        return (await axios.put(`api/admin/entra/links/${userId}`, { expectedUpn, objectId })).data as EntraLink;
    }

    public async deleteLink(userId: string): Promise<void> {
        await axios.delete(`api/admin/entra/links/${userId}`);
    }
}
