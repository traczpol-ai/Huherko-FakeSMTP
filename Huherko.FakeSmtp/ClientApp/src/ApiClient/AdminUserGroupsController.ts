import axios from "axios";

export interface UserGroupMember {
    userId: string;
    userName: string;
    displayName: string | null;
}

export interface UserGroup {
    id: number;
    name: string;
    description: string | null;
    isEnabled: boolean;
    canMarkMessagesRead: boolean;
    canDeleteMessages: boolean;
    canViewAllRecipients: boolean;
    createdAt: string;
    updatedAt: string | null;
    members: UserGroupMember[];
}

export interface UserGroupRequest {
    name?: string;
    description?: string | null;
    isEnabled?: boolean;
    canMarkMessagesRead?: boolean;
    canDeleteMessages?: boolean;
    canViewAllRecipients?: boolean;
    memberIds?: string[];
}

/** Client of /api/admin/user-groups (ADR-053, administrators only). */
export default class AdminUserGroupsController {
    private apiBaseUrl = `api/admin/user-groups`;

    public async list(): Promise<UserGroup[]> {
        return (await axios.get(this.apiBaseUrl)).data as UserGroup[];
    }

    public async create(request: UserGroupRequest): Promise<UserGroup> {
        return (await axios.post(this.apiBaseUrl, request)).data as UserGroup;
    }

    public async update(id: number, request: UserGroupRequest): Promise<UserGroup> {
        return (await axios.put(`${this.apiBaseUrl}/${id}`, request)).data as UserGroup;
    }

    public async delete(id: number): Promise<void> {
        await axios.delete(`${this.apiBaseUrl}/${id}`);
    }
}
