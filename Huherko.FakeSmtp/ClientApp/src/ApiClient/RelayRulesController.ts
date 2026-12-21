import axios from "axios";

/** Reguły relay z /api/admin/relay-rules (ADR-048). Brak reguł = nic nie wychodzi na zewnątrz. */
export type RelayRuleConditionType =
    "SENDER_EMAIL" | "SENDER_DOMAIN" | "RECIPIENT_EMAIL" | "RECIPIENT_DOMAIN" |
    "SOURCE_IP" | "SOURCE_HOST" | "RELAY_HOST" | "RELAY_IP";

export type RelayRuleAction = "FORWARD" | "REDIRECT" | "BLOCK";
export type RelayRuleScope = "AUTOMATIC" | "MANUAL" | "BOTH";

export interface RelayRuleCondition {
    type: RelayRuleConditionType;
    value: string;
}

export interface RelayRule {
    id?: number;
    name: string;
    isEnabled: boolean;
    action: RelayRuleAction;
    scope: RelayRuleScope;
    redirectTo: string[];
    /** Serwer SMTP reguły (IP albo nazwa DNS); wymagany dla FORWARD i REDIRECT (ADR-090). */
    targetHost: string | null;
    targetPort: number | null;
    targetTlsMode: string | null;
    /** Login do serwera reguły; pusty = bez uwierzytelnienia. */
    targetLogin?: string | null;
    /** Tylko do zapisu: puste przy niezmienionym loginie = zachowaj hasło reguły. Odczyt nigdy go nie zawiera. */
    targetPassword?: string | null;
    hasTargetPassword?: boolean;
    /** Adres nadawcy przy wysyłce przez regułę; pusty = oryginalny nadawca. */
    senderAddress?: string | null;
    conditions: RelayRuleCondition[];
    /** ADR-057: warunki jako wyrażenie AND/OR/nawiasy; przy zapisie zastępuje listę conditions. */
    expression?: string;
    warnings?: string[];
}

export interface RelayRulesView {
    version: string;
    relayEnabled: boolean;
    externalDeliveryAllowed: boolean;
    legacyAutoRelaySettingsIgnored: boolean;
    rules: RelayRule[];
}

export interface RelayRuleTestInput {
    messageId?: string | null;
    sender?: string;
    recipients?: string[];
    clientIp?: string;
    clientName?: string;
    receivedHeaders?: string;
    mode?: "AUTOMATIC" | "MANUAL";
    rules?: RelayRule[];
}

export interface RelayRuleTestDecision {
    recipient: string;
    ruleIndex: number | null;
    ruleName: string | null;
    action: RelayRuleAction | "NO_MATCH";
    targets: string[];
    server: string | null;
}

export interface RelayRuleTestView {
    mode: string;
    relayEnabled: boolean;
    facts: {
        senderAddresses: string[];
        senderDomains: string[];
        clientIp: string | null;
        clientName: string | null;
        receivedHosts: string[];
        receivedIps: string[];
    };
    decisions: RelayRuleTestDecision[];
}

/** Odpowiedź 400/409: ValidationProblemDetails z błędami pól (np. rules[0].conditions[1].value). */
export interface RelayRulesProblem {
    title: string;
    status: number;
    errors: Record<string, string[]>;
}

export default class RelayRulesController {
    private readonly url = "api/admin/relay-rules";

    public async get(): Promise<RelayRulesView> {
        return (await axios.get(this.url)).data as RelayRulesView;
    }

    public async replace(rules: RelayRule[], expectedVersion: string): Promise<{ ok: true, view: RelayRulesView } | { ok: false, problem: RelayRulesProblem }> {
        const response = await axios.put(this.url, { rules: rules.map(toInput), expectedVersion },
            { validateStatus: s => s === 200 || s === 400 || s === 409 });
        return response.status === 200
            ? { ok: true, view: response.data as RelayRulesView }
            : { ok: false, problem: response.data as RelayRulesProblem };
    }

    public async test(input: RelayRuleTestInput): Promise<{ ok: true, result: RelayRuleTestView } | { ok: false, problem: RelayRulesProblem }> {
        const body = { ...input, rules: input.rules ? input.rules.map(toInput) : undefined };
        const response = await axios.post(`${this.url}/test`, body, { validateStatus: s => s === 200 || s === 400 || s === 404 });
        if (response.status === 200) {
            return { ok: true, result: response.data as RelayRuleTestView };
        }

        const problem = response.status === 404
            ? { title: "Message not found.", status: 404, errors: {} }
            : response.data as RelayRulesProblem;
        return { ok: false, problem };
    }
}

/** Request body for one rule. The expression is the rule's conditions: dropping it makes the server answer "a rule must have at least one condition". */
export function toInput(rule: RelayRule) {
    return {
        id: rule.id ?? null,
        name: rule.name,
        isEnabled: rule.isEnabled,
        action: rule.action,
        scope: rule.scope,
        redirectTo: rule.action === "REDIRECT" ? rule.redirectTo.filter(a => a.trim() !== "") : [],
        targetHost: rule.action !== "BLOCK" && rule.targetHost?.trim() ? rule.targetHost.trim() : null,
        targetPort: rule.action !== "BLOCK" && rule.targetHost?.trim() ? rule.targetPort : null,
        targetTlsMode: rule.action !== "BLOCK" && rule.targetHost?.trim() ? rule.targetTlsMode : null,
        targetLogin: rule.action !== "BLOCK" && rule.targetLogin?.trim() ? rule.targetLogin.trim() : null,
        targetPassword: rule.action !== "BLOCK" && rule.targetPassword ? rule.targetPassword : null,
        senderAddress: rule.action !== "BLOCK" && rule.senderAddress?.trim() ? rule.senderAddress.trim() : null,
        conditions: rule.conditions.map(c => ({ type: c.type, value: c.value })),
        expression: rule.expression ?? "",
    };
}
