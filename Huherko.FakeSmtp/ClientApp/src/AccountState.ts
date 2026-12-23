import { clearPreviewDeviceLock } from "@/components/utils/previewDeviceLock";
import ClientSettingsManager from "@/ApiClient/ClientSettingsManager";
import AccountController, { AccountInfo } from "./ApiClient/AccountController";

let current: AccountInfo | null = null;
let pending: Promise<AccountInfo> | null = null;
let signedIn = false;
const signedInListeners: Array<() => void> = [];

/** Calls back each time the user gets access to the panel: after the page loads with a valid session and after a sign-in. */
export function onSignedIn(callback: () => void) {
    signedInListeners.push(callback);
}

function setCurrent(account: AccountInfo | null) {
    current = account;
    // While a password change or a passkey is still required, the API refuses everything else.
    const now = !!account?.isAuthenticated && !account.mustChangePassword && !account.passkeyEnrollmentRequired;
    const changed = now && !signedIn;
    signedIn = now;
    if (changed) signedInListeners.forEach(callback => callback());
}

/** Bieżący stan sesji z /api/account/me, pamiętany do odświeżenia (etap 3c). */
export async function getAccount(refresh = false): Promise<AccountInfo> {
    if (current && !refresh) {
        return current;
    }
    if (!pending) {
        pending = new AccountController().me()
            .then(a => { setCurrent(a); return a; })
            .finally(() => { pending = null; });
    }
    return pending;
}

export function setAccount(account: AccountInfo | null) {
    setCurrent(account);
    if (account === null) {
        clearPreviewDeviceLock();
        // Without stored settings there is nothing to reset, and storing them here would hide the defaults of the server.
        if (ClientSettingsManager.getStoredSettings()) {
            ClientSettingsManager.updateClientSettings({ previewDevice: undefined });
        }
    }
}

export function getCachedAccount(): AccountInfo | null {
    return current;
}
