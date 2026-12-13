import axios from "axios";

export interface AccountInfo {
    isAuthenticated: boolean;
    userName: string | null;
    role: string | null;
    isAdministrator: boolean;
    mustChangePassword: boolean;
    canMarkMessagesRead: boolean;
    canDeleteMessages: boolean;
    setupRequired: boolean;
    /** ADR-076: hasło poprawne, ale trzeba jeszcze potwierdzić passkey (sesja jeszcze nie istnieje). */
    passkeyRequired?: boolean;
    passkeyTicket?: string | null;
    passkeyOptions?: any;
    /** ADR-076: konto wymaga passkey i nie ma żadnego; dostępna tylko rejestracja. */
    passkeyEnrollmentRequired?: boolean;
}

/** Klient /api/account (etap 3c). Token antiforgery dokłada axios z cookie XSRF-TOKEN. */
export default class AccountController {
    private apiBaseUrl = `api/account`;

    public async me(): Promise<AccountInfo> {
        return (await axios.get(`${this.apiBaseUrl}/me`)).data as AccountInfo;
    }

    public async login(userName: string, password: string): Promise<AccountInfo> {
        return (await axios.post(`${this.apiBaseUrl}/login`, { userName, password })).data as AccountInfo;
    }

    public async logout(): Promise<AccountInfo> {
        return (await axios.post(`${this.apiBaseUrl}/logout`)).data as AccountInfo;
    }

    public async changePassword(currentPassword: string, newPassword: string, confirmPassword: string): Promise<AccountInfo> {
        return (await axios.post(`${this.apiBaseUrl}/change-password`, { currentPassword, newPassword, confirmPassword })).data as AccountInfo;
    }
}

/** Komunikaty błędów z odpowiedzi API ({ errors: [...] }) albo ogólny komunikat. */
export function getErrorMessages(e: any, fallback: string): string[] {
    const errors = e?.response?.data?.errors;
    if (Array.isArray(errors) && errors.length > 0) {
        return errors.map((x: any) => String(x));
    }
    return [fallback];
}
