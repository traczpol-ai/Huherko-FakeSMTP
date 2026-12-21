import type { RelayRule } from "./RelayRulesController";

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
