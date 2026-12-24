import test from "node:test";
import assert from "node:assert/strict";
import { parkStyles } from "../src/components/utils/editorStyles.ts";

test("style attributes of tags are renamed", () => {
    assert.equal(parkStyles(`<p style="color:red">a</p><b id=x STYLE = 'x'>b</b>`), `<p data-parked-style="color:red">a</p><b id=x data-parked-style = 'x'>b</b>`);
    assert.equal(parkStyles(`<p id="a"style="b">`), `<p id="a"data-parked-style="b">`);
});

test("text, attribute values and other attributes stay as they are", () => {
    for (const html of [`style="a"`, `<p title="a style='b'">x style="c"</p>`, `<a href="?a> style=1">x</a>`, `<p data-style="a" styled="b">`, `a < b style="c"`]) {
        assert.equal(parkStyles(html), html);
    }
});
