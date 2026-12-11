import axios from "axios";

export type AclObjectKind = "Ip" | "Email" | "Domain";

export interface AclObjectGroup {
    id: number;
    name: string;
    description: string | null;
    kind: AclObjectKind;
    entryCount: number;
    usedByRules: number;
    entries: string[];
    createdAt: string;
    updatedAt: string | null;
}

export interface AclObjectRequest {
    name?: string;
    description?: string | null;
    kind?: AclObjectKind;
    entries?: string[];
}

/** Client of /api/admin/acl-objects (ADR-055, administrators only). */
export default class AdminAclObjectsController {
    private apiBaseUrl = `api/admin/acl-objects`;

    public async list(): Promise<AclObjectGroup[]> {
        return (await axios.get(this.apiBaseUrl)).data as AclObjectGroup[];
    }

    public async get(id: number): Promise<AclObjectGroup> {
        return (await axios.get(`${this.apiBaseUrl}/${id}`)).data as AclObjectGroup;
    }

    public async create(request: AclObjectRequest): Promise<AclObjectGroup> {
        return (await axios.post(this.apiBaseUrl, request)).data as AclObjectGroup;
    }

    public async update(id: number, request: AclObjectRequest): Promise<AclObjectGroup> {
        return (await axios.put(`${this.apiBaseUrl}/${id}`, request)).data as AclObjectGroup;
    }

    public async delete(id: number): Promise<void> {
        await axios.delete(`${this.apiBaseUrl}/${id}`);
    }
}
