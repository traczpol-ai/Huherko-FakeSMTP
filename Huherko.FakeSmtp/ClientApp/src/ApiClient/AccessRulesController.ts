import axios from "axios";

export interface AccessRule {
    id?: number;
    type: string;
    value: string;
    isEnabled: boolean;
}

export interface AccessRuleGroup {
    id: number;
    operator: "OR" | "AND";
    isEnabled: boolean;
    rules: AccessRule[];
    groups: AccessRuleGroup[];
}

export interface AccessRules {
    userId: string;
    userName: string;
    role: string;
    isEnabled: boolean;
    rulesApply: boolean;
    isSimple: boolean;
    version: string;
    groups: AccessRuleGroup[];
}

export interface AccessPreviewMessage {
    id: string;
    mailbox: string;
    receivedDate: string;
    from: string | null;
    deliveredTo: string | null;
    subject: string | null;
    isUnread: boolean;
}

export interface AccessPreview {
    access: "All" | "Rules" | "None";
    accountEnabled: boolean;
    total: number;
    unread: number;
    mailboxes: { name: string; total: number }[];
    recent: AccessPreviewMessage[];
}

/** Body zapisu/podglądu w modelu v1: lista reguł = jedna grupa OR. */
export interface AccessRulesInput {
    expectedVersion?: string;
    rules: { type: string; value: string; isEnabled: boolean }[];
}

/** Opis typów reguł z ADR-006 dla formularza. */
export const accessRuleTypes: { type: string; label: string; placeholder: string }[] = [
    { type: "RECIPIENT_EMAIL", label: "Recipient address (RCPT TO)", placeholder: "alice@example.com" },
    { type: "ENVELOPE_SENDER", label: "Envelope sender (MAIL FROM)", placeholder: "app@example.com" },
    { type: "HEADER_FROM", label: "From header address", placeholder: "noreply@example.com" },
    { type: "SENDER_DOMAIN", label: "Sender domain (envelope or From header)", placeholder: "example.com" },
    { type: "SOURCE_IP", label: "Client IP address", placeholder: "10.0.0.5" },
    { type: "SOURCE_IP_SUBNET", label: "Client IP subnet (CIDR)", placeholder: "10.0.0.0/24" },
    { type: "SMTP_LISTENER", label: "SMTP listener (port or address:port)", placeholder: "2525" },
];

/** Klient /api/admin/users/{id}/access-rules (etap 10a, tylko Administrator). */
export default class AccessRulesController {
    private url(userId: string) {
        return `api/admin/users/${encodeURIComponent(userId)}/access-rules`;
    }

    public async get(userId: string): Promise<AccessRules> {
        return (await axios.get(this.url(userId))).data as AccessRules;
    }

    public async replace(userId: string, input: AccessRulesInput): Promise<AccessRules> {
        return (await axios.put(this.url(userId), input)).data as AccessRules;
    }

    public async getExpression(userId: string): Promise<{ expression: string; version: string }> {
        return (await axios.get(`${this.url(userId)}/expression`)).data;
    }

    public async replaceFromExpression(userId: string, expression: string, expectedVersion?: string): Promise<AccessRules> {
        return (await axios.put(`${this.url(userId)}/expression`, { expression, expectedVersion })).data as AccessRules;
    }

    public async getGroupExpression(groupId: number): Promise<{ expression: string; version: string }> {
        return (await axios.get(`api/admin/user-groups/${groupId}/access-rules/expression`)).data;
    }

    public async replaceGroupFromExpression(groupId: number, expression: string, expectedVersion?: string): Promise<AccessRules> {
        return (await axios.put(`api/admin/user-groups/${groupId}/access-rules/expression`, { expression, expectedVersion })).data as AccessRules;
    }

    public async preview(userId: string, proposed?: AccessRulesInput): Promise<AccessPreview> {
        const response = proposed
            ? await axios.post(`${this.url(userId)}/preview`, proposed)
            : await axios.get(`${this.url(userId)}/preview`);
        return response.data as AccessPreview;
    }
}

/**
 * Błędy ValidationProblemDetails ({ errors: { "rules[0].value": ["..."] } }) jako mapa pole → komunikat
 * oraz lista komunikatów ogólnych (pola spoza reguł, inne formaty błędów).
 */
export function getFieldErrors(e: any, fallback: string): { fields: Record<string, string>; general: string[] } {
    const data = e?.response?.data;
    const errors = data?.errors;
    const fields: Record<string, string> = {};
    const general: string[] = [];
    if (errors && !Array.isArray(errors) && typeof errors === "object") {
        for (const [key, messages] of Object.entries(errors)) {
            const text = Array.isArray(messages) ? messages.join(" ") : String(messages);
            if (/^rules\[\d+\]/.test(key)) {
                fields[key] = text;
            } else {
                general.push(text);
            }
        }
    } else if (Array.isArray(errors)) {
        general.push(...errors.map((x: any) => String(x)));
    }
    if (Object.keys(fields).length === 0 && general.length === 0) {
        general.push(fallback);
    }
    return { fields, general };
}

export interface AccessSample {
    envelopeFrom: string;
    headerFrom: string;
    recipients: string[];
    clientAddress: string;
    localPort: number | null;
}

export interface AccessExpressionTestResult {
    valid: boolean;
    errors: { position: number; message: string }[];
    normalized: string | null;
    matches: boolean[];
}

/** Client of /api/admin/access-expressions (ADR-054): validates an expression and tests it on sample messages. */
export async function testAccessExpression(expression: string, samples: AccessSample[]): Promise<AccessExpressionTestResult> {
    return (await axios.post("api/admin/access-expressions/test", { expression, samples })).data as AccessExpressionTestResult;
}
