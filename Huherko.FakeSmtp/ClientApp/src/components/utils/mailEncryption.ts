/** ADR-099: IMAP and POP3 are encrypted by default; only an administrator who accepts the risk turns that off. */
export interface MailEncryptionSettings {
    imapTlsMode?: string;
    imapSecureConnectionRequired?: boolean;
    pop3TlsMode?: string;
    pop3SecureConnectionRequired?: boolean;
}

/** True when a client can send its password without encryption. */
export function acceptsClearTextPasswords(tlsMode: string | undefined, secureConnectionRequired: boolean | undefined): boolean {
    if (tlsMode === "ImplicitTls") return false;
    return tlsMode !== "StartTls" || secureConnectionRequired === false;
}

/** The protocols that lose their encryption with this change. Empty = there is nothing to confirm. */
export function protocolsLosingEncryption(before: MailEncryptionSettings, after: MailEncryptionSettings): string[] {
    const lost: string[] = [];
    if (acceptsClearTextPasswords(after.imapTlsMode, after.imapSecureConnectionRequired)
        && !acceptsClearTextPasswords(before.imapTlsMode, before.imapSecureConnectionRequired)) lost.push("IMAP");
    if (acceptsClearTextPasswords(after.pop3TlsMode, after.pop3SecureConnectionRequired)
        && !acceptsClearTextPasswords(before.pop3TlsMode, before.pop3SecureConnectionRequired)) lost.push("POP3");
    return lost;
}

export const encryptionRiskTitle = "Turn off encryption";

export function encryptionRiskText(protocols: string[]): string {
    return `${protocols.join(" and ")} will accept passwords without encryption. Anyone who can watch the network can read the logins, the passwords and the mail. `
        + "The change is recorded in the audit log with your name. Do you accept this risk?";
}

export const encryptionRiskOptions = { confirmButtonText: "Accept the risk", cancelButtonText: "Cancel", type: "warning" as const };
