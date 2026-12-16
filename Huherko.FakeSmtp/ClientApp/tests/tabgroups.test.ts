import test from "node:test";
import assert from "node:assert/strict";
import { tabGroups, tabGroupOf, settingsPanelTabs, settingsPanelRoutes } from "../src/components/utils/tabGroups.ts";

test("every administrator tab belongs to exactly one group", () => {
    const all = tabGroups.flatMap(g => g.tabs);
    assert.equal(new Set(all).size, all.length);
    assert.equal(all.length, 8);
});

test("grouping follows the requested sets", () => {
    assert.deepEqual(tabGroupOf("users")?.tabs, ["users", "usergroups", "objectgroups"]);
    assert.equal(tabGroupOf("audit")?.id, "monitoring");
});

test("server settings live only in Settings, old routes map to its panels", () => {
    assert.equal(tabGroups.find(g => g.id === "server"), undefined);
    for (const t of settingsPanelTabs) assert.equal(tabGroupOf(t), undefined, t);
    assert.deepEqual(Object.values(settingsPanelRoutes).sort(), [...settingsPanelTabs].sort());
    assert.equal(settingsPanelRoutes["/relay-rules"], "relayrules");
    assert.equal(settingsPanelRoutes["/tls-certificate"], "tlscertificate");
});

test("API tokens admin panel is a Settings tab with its own route", () => {
    assert.ok(settingsPanelTabs.includes("apitokens"));
    assert.equal(settingsPanelRoutes["/api-tokens"], "apitokens");
});

test("other tabs stay outside the groups", () => {
    for (const t of ["messages", "wiki", "apibrowser"]) assert.equal(tabGroupOf(t), undefined);
});

test("every grouped tab has a menu label", async () => {
    const { tabLabels } = await import("../src/components/utils/tabGroups.ts");
    for (const g of tabGroups) for (const t of g.tabs) assert.ok(tabLabels[t], t);
    for (const t of settingsPanelTabs) assert.ok(tabLabels[t], t);
});

test("Settings navigation groups cover every section exactly once", async () => {
    const { settingsNavGroups, settingsTabLabels } = await import("../src/components/utils/tabGroups.ts");
    const all = settingsNavGroups.flatMap(g => g.tabs);
    assert.equal(new Set(all).size, all.length);
    for (const t of all) assert.ok(settingsTabLabels[t], t);
    for (const t of settingsPanelTabs) assert.ok(all.includes(t), t);
});
