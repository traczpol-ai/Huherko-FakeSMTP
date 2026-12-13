import axios from "axios";
import { AccountInfo } from "./AccountController";

export interface PasskeyInfo {
    id: string;
    name: string;
    createdAt: string;
    lastUsedAt: string | null;
    /** Passkey może być synchronizowany między urządzeniami (BE); false = związany z jednym urządzeniem. */
    synced: boolean;
    transports: string | null;
}

export interface PasskeyList {
    eligible: boolean;
    required: boolean;
    deviceBoundOnly: boolean;
    passkeys: PasskeyInfo[];
}

/** Klient /api/account/passkeys (ADR-076). */
export default class PasskeysController {
    private apiBaseUrl = `api/account/passkeys`;

    public async list(): Promise<PasskeyList> {
        return (await axios.get(this.apiBaseUrl)).data as PasskeyList;
    }

    public async options(): Promise<any> {
        return (await axios.post(`${this.apiBaseUrl}/options`)).data;
    }

    public async register(name: string, credential: any): Promise<PasskeyInfo> {
        return (await axios.post(this.apiBaseUrl, { name, credential })).data as PasskeyInfo;
    }

    public async remove(id: string): Promise<void> {
        await axios.delete(`${this.apiBaseUrl}/${id}`);
    }

    public async loginWithPasskey(ticket: string, credential: any): Promise<AccountInfo> {
        return (await axios.post(`api/account/login/passkey`, { ticket, credential })).data as AccountInfo;
    }
}
