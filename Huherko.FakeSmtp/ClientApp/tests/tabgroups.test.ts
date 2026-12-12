import test from "node:test";
import assert from "node:assert/strict";
import { tabGroups, tabGroupOf } from "../src/components/utils/tabGroups.ts";

test("every administrator tab belongs to exactly one group", () => {
    const all = tabGroups.flatMap(g => g.tabs);
    assert.equal(new Set(all).size, all.length);
    assert.equal(all.length, 13);
});

test("grouping follows the requested sets", () => {
    assert.deepEqual(tabGroupOf("users")?.tabs, ["users", "usergroups", "objectgroups"]);
    assert.equal(tabGroupOf("audit")?.id, "monitoring");
    assert.equal(tabGroupOf("relayrules")?.id, "server");
    assert.equal(tabGroupOf("entra")?.id, "server");
});

test("other tabs stay outside the groups", () => {
    for (const t of ["messages", "wiki", "apibrowser"]) assert.equal(tabGroupOf(t), undefined);
});

test("every grouped tab has a menu label", async () => {
    const { tabLabels } = await import("../src/components/utils/tabGroups.ts");
    for (const g of tabGroups) for (const t of g.tabs) assert.ok(tabLabels[t], t);
});
