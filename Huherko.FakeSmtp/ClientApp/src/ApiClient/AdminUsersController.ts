import axios from "axios";

export interface AdminUser {
    id: string;
    userName: string;
    displayName: string | null;
    role: string;
    isEnabled: boolean;
    mustChangePassword: boolean;
    canMarkMessagesRead: boolean;
    canDeleteMessages: boolean;
    canViewAllRecipients: boolean;
    /** ADR-079: domyślna skrzynka konta dla poczty wysłanej po SMTP AUTH; null = Default. */
    defaultMailbox: string | null;
    isLockedOut: boolean;
    lockoutEnd: string | null;
    createdAt: string;
    updatedAt: string | null;
    lastLoginAt: string | null;
    /** Liczba włączonych reguł ACL (etap 10a). */
    accessRuleCount: number;
    /** "Local" (hasło) albo "Entra" (konto bez hasła, ADR-067). */
    authMethod: "Local" | "Entra";
    /** UPN/e-mail Entra (konta Entra); null dla kont lokalnych. */
    entraUpn: string | null;
    /** Tenant ID (GUID) dzierżawcy konta Entra (ADR-072); null dla kont lokalnych. */
    entraTenantId: string | null;
    /** Czy konto Entra ma już stały object-id (po pierwszym logowaniu). */
    entraLinked: boolean;
    /** ADR-076: administrator wymaga passkey na tym koncie. */
    passkeyRequired: boolean;
    passkeyCount: number;
    /** ADR-078: wymaganie wynika z ustawienia globalnego. */
    passkeyRequiredGlobally: boolean;
}

export interface CreateUserRequest {
    userName: string;
    displayName: string | null;
    role: string;
    password: string;
    confirmPassword: string;
    canMarkMessagesRead: boolean;
    canDeleteMessages: boolean;
    canViewAllRecipients: boolean;
    defaultMailbox?: string | null;
    /** "Local" (domyślnie) albo "Entra": bez hasła, wiązanie po e-mailu przy pierwszym logowaniu. */
    authMethod?: "Local" | "Entra";
    /** E-mail/UPN Entra; gdy pusty, używany jest login. */
    entraUpn?: string | null;
    /** Tenant ID (GUID) skonfigurowanego dzierżawcy; pusty = jedyny skonfigurowany (ADR-072). */
    entraTenantId?: string | null;
}

export interface UpdateUserRequest {
    userName?: string;
    displayName?: string | null;
    role?: string;
    isEnabled?: boolean;
    mustChangePassword?: boolean;
    canMarkMessagesRead?: boolean;
    canDeleteMessages?: boolean;
    canViewAllRecipients?: boolean;
    /** Pusty ciąg = Default, undefined = bez zmiany. */
    defaultMailbox?: string;
    passkeyRequired?: boolean;
}

/** ADR-079: stan przestarzałej listy ServerOptions.Users (SMTP AUTH) i jej import do kont w bazie. */
export interface LegacyUsersStatus {
    importable: string[];
    alreadyAccounts: string[];
    withoutPassword: string[];
}

export interface LegacyUsersImportResult {
    imported: string[];
    skipped: string[];
}

/** Klient /api/admin/users (etap 4, tylko Administrator). Hasła są wyłącznie wysyłane, API ich nie zwraca. */
export default class AdminUsersController {
    private apiBaseUrl = `api/admin/users`;

    public async list(): Promise<AdminUser[]> {
        return (await axios.get(this.apiBaseUrl)).data as AdminUser[];
    }

    public async create(request: CreateUserRequest): Promise<AdminUser> {
        return (await axios.post(this.apiBaseUrl, request)).data as AdminUser;
    }

    public async update(id: string, request: UpdateUserRequest): Promise<AdminUser> {
        return (await axios.put(`${this.apiBaseUrl}/${encodeURIComponent(id)}`, request)).data as AdminUser;
    }

    public async resetPassword(id: string, newPassword: string, confirmPassword: string): Promise<AdminUser> {
        return (await axios.post(`${this.apiBaseUrl}/${encodeURIComponent(id)}/reset-password`, { newPassword, confirmPassword })).data as AdminUser;
    }

    public async unlock(id: string): Promise<AdminUser> {
        return (await axios.post(`${this.apiBaseUrl}/${encodeURIComponent(id)}/unlock`)).data as AdminUser;
    }

    /** ADR-076: usuwa wszystkie passkeys konta (odzyskanie dostępu). */
    public async resetPasskeys(id: string): Promise<AdminUser> {
        return (await axios.delete(`${this.apiBaseUrl}/${encodeURIComponent(id)}/passkeys`)).data as AdminUser;
    }

    public async legacyUsersStatus(): Promise<LegacyUsersStatus> {
        return (await axios.get(`api/admin/legacy-users`)).data as LegacyUsersStatus;
    }

    public async importLegacyUsers(): Promise<LegacyUsersImportResult> {
        return (await axios.post(`api/admin/legacy-users/import`)).data as LegacyUsersImportResult;
    }

    public async delete(id: string): Promise<void> {
        await axios.delete(`${this.apiBaseUrl}/${encodeURIComponent(id)}`);
    }
}
