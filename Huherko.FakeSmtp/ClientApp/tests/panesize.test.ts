import test from "node:test";
import assert from "node:assert/strict";
import { paneSizeFromEvent, loadPaneSize, savePaneSize } from "../src/components/utils/paneSize.ts";

function fakeStorage(initial: Record<string, string> = {}) {
    const data = { ...initial };
    return { data, getItem: (k: string) => (k in data ? data[k] : null), setItem: (k: string, v: string) => { data[k] = v; } };
}

test("reads size from the splitpanes v4 event payload", () => {
    assert.equal(paneSizeFromEvent({ panes: [{ size: 63.5 }, { size: 36.5 }] }), 63.5);
    assert.equal(paneSizeFromEvent([{ size: 30 }]), 30);
    assert.equal(paneSizeFromEvent({}), null);
});

test("user's dragged width is saved and wins over the default", () => {
    const s = fakeStorage();
    assert.equal(loadPaneSize(s, "k", 50), 50);
    savePaneSize(s, "k", { panes: [{ size: 62 }, { size: 38 }] });
    assert.equal(loadPaneSize(s, "k", 50), 62);
});

test("garbage in storage falls back to the default and is never written", () => {
    const s = fakeStorage({ k: "undefined" });
    assert.equal(loadPaneSize(s, "k", 50), 50);
    savePaneSize(s, "k", {});
    assert.equal(s.data.k, "undefined");
});
