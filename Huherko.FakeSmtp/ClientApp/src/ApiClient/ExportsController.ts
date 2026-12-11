import axios from "axios";

export interface ExportColumnInfo { key: string; label: string; isDefault: boolean; }
export interface ExportOptionsInfo { permissions: string[]; formats: string[]; columns: ExportColumnInfo[]; }

export interface ExportRequest {
    format?: string;
    mode?: "selected" | "folders" | "search" | "all";
    messageIds?: string[];
    folders?: string[];
    includeSubfolders?: boolean;
    searchTerms?: string | null;
    dateFrom?: string | null;
    dateTo?: string | null;
    targetUserId?: string | null;
    columns?: string[];
    options?: Record<string, string>;
    templateId?: string | null;
}

export interface ExportJob {
    id: string;
    format: string;
    status: "Queued" | "Running" | "Completed" | "Failed" | "Cancelled" | "Expired";
    totalCount: number;
    processedCount: number;
    errorCount: number;
    progressPercent: number;
    messages: string[];
    fileName: string | null;
    fileSize: number;
    canDownload: boolean;
    createdAt: string;
    finishedAt: string | null;
    expiresAt: string | null;
}

export interface ExportTemplate {
    id: string;
    name: string;
    format: string;
    isGlobal: boolean;
    columns: string[] | null;
    options: Record<string, string> | null;
    folders: string[] | null;
    includeSubfolders: boolean;
    searchTerms: string | null;
    dateFrom: string | null;
    dateTo: string | null;
}

export interface ExportPermissionSubject { id: string; name: string; permissions: string[]; isAdministrator: boolean; }
export interface ExportPermissionsList { allPermissions: string[]; users: ExportPermissionSubject[]; groups: ExportPermissionSubject[]; }

/** Client of /api/exports (ADR-064) and /api/admin/export-permissions. */
export default class ExportsController {
    public async options(): Promise<ExportOptionsInfo> {
        return (await axios.get(`api/exports/options`)).data as ExportOptionsInfo;
    }

    public async create(request: ExportRequest): Promise<ExportJob> {
        return (await axios.post(`api/exports`, request)).data as ExportJob;
    }

    public async get(id: string): Promise<ExportJob> {
        return (await axios.get(`api/exports/${id}`)).data as ExportJob;
    }

    public async list(): Promise<ExportJob[]> {
        return (await axios.get(`api/exports`)).data as ExportJob[];
    }

    public async cancelOrDelete(id: string): Promise<ExportJob> {
        return (await axios.delete(`api/exports/${id}`)).data as ExportJob;
    }

    public downloadUrl(id: string): string {
        return `api/exports/${id}/download`;
    }

    public async templates(): Promise<ExportTemplate[]> {
        return (await axios.get(`api/exports/templates`)).data as ExportTemplate[];
    }

    public async saveTemplate(id: string | null, template: Partial<ExportTemplate>): Promise<ExportTemplate> {
        return id
            ? (await axios.put(`api/exports/templates/${id}`, template)).data as ExportTemplate
            : (await axios.post(`api/exports/templates`, template)).data as ExportTemplate;
    }

    public async deleteTemplate(id: string): Promise<void> {
        await axios.delete(`api/exports/templates/${id}`);
    }

    public async permissions(): Promise<ExportPermissionsList> {
        return (await axios.get(`api/admin/export-permissions`)).data as ExportPermissionsList;
    }

    public async setUserPermissions(id: string, permissions: string[]): Promise<void> {
        await axios.put(`api/admin/export-permissions/users/${id}`, { permissions });
    }

    public async setGroupPermissions(id: string, permissions: string[]): Promise<void> {
        await axios.put(`api/admin/export-permissions/groups/${id}`, { permissions });
    }
}
