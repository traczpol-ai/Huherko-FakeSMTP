import AccountController, { AccountInfo } from "./ApiClient/AccountController";

let current: AccountInfo | null = null;
let pending: Promise<AccountInfo> | null = null;

/** Bieżący stan sesji z /api/account/me, pamiętany do odświeżenia (etap 3c). */
export async function getAccount(refresh = false): Promise<AccountInfo> {
    if (current && !refresh) {
        return current;
    }
    if (!pending) {
        pending = new AccountController().me()
            .then(a => { current = a; return a; })
            .finally(() => { pending = null; });
    }
    return pending;
}

export function setAccount(account: AccountInfo | null) {
    current = account;
}

export function getCachedAccount(): AccountInfo | null {
    return current;
}
