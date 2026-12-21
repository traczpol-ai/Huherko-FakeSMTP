import test from "node:test";
import assert from "node:assert/strict";
import { toInput } from "../src/ApiClient/RelayRulesController.ts";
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
