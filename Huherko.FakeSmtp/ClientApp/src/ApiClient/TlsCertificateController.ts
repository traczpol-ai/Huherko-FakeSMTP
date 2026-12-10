import axios from "axios";

/** Certyfikat TLS z /api/admin/tls-certificate (ADR-047). Hasło PFX idzie tylko w treści multipart, nigdy w odpowiedzi. */
export interface TlsCertificateDetails {
    subject: string;
    issuer: string;
    thumbprint: string;
    sha256Fingerprint: string;
    serialNumber: string;
    notBefore: string;
    notAfter: string;
    dnsNames: string[];
    keyAlgorithm: string | null;
    keySize: number | null;
    hasPrivateKey: boolean;
    isSelfSigned: boolean;
    daysRemaining: number;
    isExpired: boolean;
    expiresSoon: boolean;
    matchesHostName: boolean;
    chainCertificates: number;
}

export type TlsCertificateSource = "Uploaded" | "Store" | "File" | "SelfSigned";

export interface TlsCertificateStatus {
    source: TlsCertificateSource;
    hostName: string;
    tlsMode: string;
    pop3TlsMode: string;
    canUpload: boolean;
    canRestore: boolean;
    fallbackSource: TlsCertificateSource;
    certificate: TlsCertificateDetails | null;
    webHttps: boolean;
    webHttpsRedirect: boolean;
    webUrls: string | null;
    webHasHttpsUrl: boolean;
    error: string | null;
    warnings: string[];
}

/** ADR-051: HTTPS panelu WWW na certyfikacie serwera i przekierowanie http -> https. */
export interface WebHttpsChange {
    enabled?: boolean;
    redirect?: boolean;
    httpsUrl?: string;
}

export interface WebHttpsResult {
    applied: boolean;
    restartRequired: boolean;
    errors: string[];
    status: TlsCertificateStatus | null;
}

export interface TlsCertificateUploadResult {
    valid: boolean;
    applied: boolean;
    errors: string[];
    warnings: string[];
    certificate: TlsCertificateDetails | null;
    status: TlsCertificateStatus | null;
}

export default class TlsCertificateController {
    private readonly url = "api/admin/tls-certificate";

    public async get(): Promise<TlsCertificateStatus> {
        return (await axios.get(this.url)).data as TlsCertificateStatus;
    }

    public async validate(file: File, password: string): Promise<TlsCertificateUploadResult> {
        return (await axios.post(`${this.url}/validate`, this.form(file, password), { validateStatus: s => s === 200 || s === 400 || s === 413 })).data;
    }

    public async upload(file: File, password: string): Promise<TlsCertificateUploadResult> {
        return (await axios.post(this.url, this.form(file, password), { validateStatus: s => s === 200 || s === 400 || s === 413 })).data;
    }

    public async restore(): Promise<TlsCertificateStatus> {
        return (await axios.delete(this.url)).data as TlsCertificateStatus;
    }

    public async setWeb(change: WebHttpsChange): Promise<WebHttpsResult> {
        return (await axios.put(`${this.url}/web`, change, { validateStatus: s => s === 200 || s === 400 })).data as WebHttpsResult;
    }

    private form(file: File, password: string): FormData {
        const form = new FormData();
        form.append("file", file, file.name);
        form.append("password", password ?? "");
        return form;
    }
}
