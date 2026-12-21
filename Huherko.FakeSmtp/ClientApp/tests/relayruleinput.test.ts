import test from "node:test";
import assert from "node:assert/strict";
import { toInput } from "../src/ApiClient/relayRuleInput.ts";
import type { RelayRule } from "../src/ApiClient/RelayRulesController.ts";

function rule(expression: string): RelayRule {
    return {
        id: null, name: "Rule 1", isEnabled: true, action: "FORWARD", scope: "BOTH", redirectTo: [],
        targetHost: "relay.test", targetPort: 25, targetTlsMode: "Auto", conditions: [], expression,
    } as unknown as RelayRule;
}

test("the typed expression is sent to the server, with or without quotes and spaces", () => {
    for (const e of ["SENDER_EMAIL = system@sygnity.pl", "SENDER_EMAIL=system@sygnity.pl", 'SENDER_EMAIL = "system@sygnity.pl"', 'SENDER_EMAIL="system@sygnity.pl"']) {
        assert.equal(toInput(rule(e)).expression, e);
    }
});

test("a rule without an expression sends an empty one, not undefined", () => {
    assert.equal(toInput(rule(undefined as unknown as string)).expression, "");
});

test("the request built by the panel carries every field the API input accepts", async () => {
    // Contract check against the server model: a property added to RelayRuleInput must also be sent by the panel.
    const { readFileSync } = await import("node:fs");
    const cs = readFileSync(new URL("../../Server/Relay/RelayRuleAdministrationService.cs", import.meta.url), "utf8");
    const body = cs.slice(cs.indexOf("class RelayRuleInput"), cs.indexOf("class RelayRuleConditionInput"));
    const props = [...body.matchAll(/public [\w<>?]+ (\w+) \{ get; set; \}/g)].map(m => m[1][0].toLowerCase() + m[1].slice(1));
    assert.ok(props.includes("expression") && props.includes("name"), `parsed properties: ${props.join(", ")}`);
    const sent = Object.keys(toInput(rule("SENDER_EMAIL = a@b.test")));
    for (const p of props) assert.ok(sent.includes(p), `RelayRuleInput.${p} is never sent by the panel (toInput)`);
});
