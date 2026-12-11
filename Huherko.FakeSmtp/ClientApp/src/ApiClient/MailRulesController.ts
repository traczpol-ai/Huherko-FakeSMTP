import axios from "axios";

/** Reguły poczty zalogowanego użytkownika (ADR-060): działają tylko na jego widok poczty. */
export type MailRuleField = "Sender" | "Recipient" | "SenderDomain" | "Subject" | "Body";
export type MailRuleOperator = "Contains" | "Equals" | "StartsWith" | "EndsWith";
export type MailRuleActionType = "MoveToFolder" | "CopyToFolder" | "MarkRead" | "MarkImportant" | "SetCategory" | "DeleteFromMyMailbox";

export interface MailRuleCondition {
    field: MailRuleField;
    operator: MailRuleOperator;
    value: string;
}

export interface MailRuleAction {
    type: MailRuleActionType;
    folder?: string | null;
    category?: string | null;
}

export interface MailRuleInput {
    name: string;
    priority?: number | null;
    isEnabled: boolean;
    stopProcessing: boolean;
    matchAll: boolean;
    conditions: MailRuleCondition[];
    actions: MailRuleAction[];
}

export interface MailRule extends MailRuleInput {
    id: string;
    priority: number;
    warnings: string[];
}

export interface MailRuleSample {
    id: string;
    from: string;
    subject: string;
    receivedDate: string;
}

export interface MailRuleTestResult {
    scanned: number;
    matched: number;
    samples: MailRuleSample[];
}

export interface MailRuleRunResult {
    scanned: number;
    matched: number;
}

export interface MailRuleDraft {
    messageId: string;
    name: string;
    senderAddress: string;
    senderDomain: string;
    subject: string;
    recipients: string[];
}

export default class MailRulesController {
    private readonly baseUrl = "/api/mail/rules";

    public async list(): Promise<MailRule[]> {
        return (await axios.get(this.baseUrl)).data as MailRule[];
    }

    public async create(input: MailRuleInput): Promise<MailRule> {
        return (await axios.post(this.baseUrl, input)).data as MailRule;
    }

    public async update(id: string, input: MailRuleInput): Promise<MailRule> {
        return (await axios.put(`${this.baseUrl}/${id}`, input)).data as MailRule;
    }

    public async remove(id: string): Promise<void> {
        await axios.delete(`${this.baseUrl}/${id}`);
    }

    /** Próba na sucho na ostatnich wiadomościach użytkownika; niczego nie zmienia. */
    public async test(input: MailRuleInput): Promise<MailRuleTestResult> {
        return (await axios.post(`${this.baseUrl}/test`, input)).data as MailRuleTestResult;
    }

    /** Wykonuje zapisaną regułę na istniejących wiadomościach użytkownika. */
    public async run(id: string): Promise<MailRuleRunResult> {
        return (await axios.post(`${this.baseUrl}/${id}/run`)).data as MailRuleRunResult;
    }

    public async fromMessage(messageId: string): Promise<MailRuleDraft> {
        return (await axios.get(`${this.baseUrl}/from-message/${encodeURIComponent(messageId)}`)).data as MailRuleDraft;
    }
}
