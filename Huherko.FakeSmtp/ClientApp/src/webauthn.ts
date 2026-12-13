/**
 * ADR-076: pomocnicy WebAuthn (passkeys). Bez zależności od Vue, aby dało się je testować w node:test.
 * Serwer (Fido2NetLib) przesyła i przyjmuje wartości binarne jako base64url; przeglądarka używa ArrayBuffer.
 */

export function b64urlToBytes(value: string): Uint8Array {
    const padded = value.replace(/-/g, "+").replace(/_/g, "/") + "=".repeat((4 - (value.length % 4)) % 4);
    const raw = atob(padded);
    const bytes = new Uint8Array(raw.length);
    for (let i = 0; i < raw.length; i++) {
        bytes[i] = raw.charCodeAt(i);
    }
    return bytes;
}

export function bytesToB64url(input: ArrayBuffer | Uint8Array): string {
    const bytes = input instanceof Uint8Array ? input : new Uint8Array(input);
    let raw = "";
    for (let i = 0; i < bytes.length; i++) {
        raw += String.fromCharCode(bytes[i]);
    }
    return btoa(raw).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function descriptors(list: any): any[] | undefined {
    if (!Array.isArray(list)) {
        return undefined;
    }
    return list.map((c: any) => {
        const d: any = { type: c.type ?? "public-key", id: b64urlToBytes(c.id) };
        if (Array.isArray(c.transports) && c.transports.length > 0) {
            d.transports = c.transports;
        }
        return d;
    });
}

/** Opcje rejestracji z serwera (JSON) -> argument navigator.credentials.create. */
export function toCreationOptions(json: any): any {
    const options: any = {
        rp: json.rp,
        user: { id: b64urlToBytes(json.user.id), name: json.user.name, displayName: json.user.displayName },
        challenge: b64urlToBytes(json.challenge),
        pubKeyCredParams: json.pubKeyCredParams,
        timeout: json.timeout,
        attestation: json.attestation ?? "none",
        authenticatorSelection: json.authenticatorSelection,
    };
    const exclude = descriptors(json.excludeCredentials);
    if (exclude && exclude.length > 0) {
        options.excludeCredentials = exclude;
    }
    return options;
}

/** Opcje logowania z serwera (JSON) -> argument navigator.credentials.get. */
export function toRequestOptions(json: any): any {
    const options: any = {
        challenge: b64urlToBytes(json.challenge),
        timeout: json.timeout,
        rpId: json.rpId,
        userVerification: json.userVerification ?? "required",
    };
    const allow = descriptors(json.allowCredentials);
    if (allow && allow.length > 0) {
        options.allowCredentials = allow;
    }
    return options;
}

/** Wynik create() -> JSON w formacie oczekiwanym przez serwer. */
export function serializeAttestation(cred: any): any {
    const response = cred.response;
    return {
        id: cred.id,
        rawId: bytesToB64url(cred.rawId),
        type: cred.type,
        clientExtensionResults: {},
        response: {
            attestationObject: bytesToB64url(response.attestationObject),
            clientDataJSON: bytesToB64url(response.clientDataJSON),
            transports: typeof response.getTransports === "function" ? response.getTransports() : [],
        },
    };
}

/** Wynik get() -> JSON w formacie oczekiwanym przez serwer. */
export function serializeAssertion(cred: any): any {
    const response = cred.response;
    const result: any = {
        id: cred.id,
        rawId: bytesToB64url(cred.rawId),
        type: cred.type,
        clientExtensionResults: {},
        response: {
            authenticatorData: bytesToB64url(response.authenticatorData),
            signature: bytesToB64url(response.signature),
            clientDataJSON: bytesToB64url(response.clientDataJSON),
        },
    };
    if (response.userHandle && response.userHandle.byteLength > 0) {
        result.response.userHandle = bytesToB64url(response.userHandle);
    }
    return result;
}

/** WebAuthn działa tylko w bezpiecznym kontekście (HTTPS albo localhost). */
export function passkeySupportProblem(): string | null {
    const w: any = typeof window !== "undefined" ? window : null;
    if (!w || !w.PublicKeyCredential || !navigator.credentials) {
        return "This browser does not support passkeys.";
    }
    if (!w.isSecureContext) {
        return "Passkeys require a secure connection: open the panel over HTTPS (or localhost).";
    }
    return null;
}

export async function createPasskeyCredential(optionsJson: any): Promise<any> {
    const cred = await navigator.credentials.create({ publicKey: toCreationOptions(optionsJson) });
    if (!cred) {
        throw new Error("No passkey was created.");
    }
    return serializeAttestation(cred);
}

export async function getPasskeyAssertion(optionsJson: any): Promise<any> {
    const cred = await navigator.credentials.get({ publicKey: toRequestOptions(optionsJson) });
    if (!cred) {
        throw new Error("No passkey was provided.");
    }
    return serializeAssertion(cred);
}

/** Czytelny komunikat dla błędów przeglądarki (anulowanie, brak authenticatora, duplikat). */
export function describePasskeyError(e: any): string {
    switch (e?.name) {
        case "NotAllowedError":
            return "The passkey request was cancelled or timed out.";
        case "InvalidStateError":
            return "This authenticator already has a passkey registered for this account.";
        case "NotSupportedError":
            return "This device cannot create a passkey that meets the server requirements.";
        case "SecurityError":
            return "The browser rejected the passkey request for this address. Open the panel using the address configured for passkeys.";
        default:
            return e?.message || "The passkey request failed.";
    }
}
