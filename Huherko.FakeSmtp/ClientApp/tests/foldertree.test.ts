import test from "node:test";
import assert from "node:assert/strict";
import { buildFolderTree, expandablePaths, dragIds } from "../src/components/utils/folderTree.ts";

const f = (id: string, name: string, parentId: string | null, path: string, kind = "Custom") =>
    ({ id, parentId, name, path, kind, isSystem: kind !== "Custom" });

test("tree nests folders under their parent and keeps sibling order", () => {
    const tree = buildFolderTree([
        f("1", "Inbox", null, "INBOX", "Inbox"),
        f("2", "Projects", null, "Projects"),
        f("3", "Beta", "2", "Projects/Beta"),
        f("4", "Alpha", "2", "Projects/Alpha"),
        f("5", "Deep", "4", "Projects/Alpha/Deep"),
    ]);
    assert.deepEqual(tree.map(n => n.path), ["INBOX", "Projects"]);
    assert.deepEqual(tree[1].children.map(n => n.label), ["Beta", "Alpha"]);
    assert.equal(tree[1].children[1].children[0].path, "Projects/Alpha/Deep");
    assert.deepEqual(expandablePaths(tree), ["Projects", "Projects/Alpha"]);
});

test("a folder with an unknown or self parent stays visible at the top level", () => {
    const tree = buildFolderTree([f("1", "Orphan", "missing", "Orphan"), f("2", "Loop", "2", "Loop")]);
    assert.deepEqual(tree.map(n => n.label), ["Orphan", "Loop"]);
});

test("dragging a checked row moves the whole selection, any other row moves alone", () => {
    assert.deepEqual(dragIds("b", ["a", "b"]), ["a", "b"]);
    assert.deepEqual(dragIds("z", ["a", "b"]), ["z"]);
    assert.deepEqual(dragIds("z", []), ["z"]);
});
