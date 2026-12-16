import test from "node:test";
import assert from "node:assert/strict";
import { buildViewportPresets, EXTRA_VIEWPORTS } from "../src/components/utils/viewportPresets.ts";

const lib = [
    { brand: "Apple", name: "iPhone 8 Plus", width: 1080, height: 1920, scale: 3 },
    { brand: "Apple", name: "iPhone 15", width: 1179, height: 2556, scale: 3 },
];

test("presets start with Normal, use CSS viewport sizes and correct wrong library values", () => {
    const p = buildViewportPresets(lib);
    assert.equal(p[0].name, "Normal");
    assert.equal(p[0].fill, true);
    const plus = p.find(x => x.name.startsWith("Apple iPhone 8 Plus"))!;
    assert.deepEqual([plus.width, plus.height], [414, 736]);
    const i15 = p.find(x => x.name.startsWith("Apple iPhone 15 "))!;
    assert.deepEqual([i15.width, i15.height], [393, 852]);
});

test("Android phones are present and names are unique", () => {
    const p = buildViewportPresets(lib);
    for (const n of ["Google Pixel 8", "Samsung Galaxy S24 Ultra", "Samsung Galaxy A54", "Xiaomi 14", "Xiaomi Redmi Note 13 Pro", "Xiaomi POCO F6", "Oppo Find X8", "Oppo Reno 12", "Oppo A78", "Huawei P60 Pro", "Huawei Mate 60 Pro", "Huawei Nova 12", "OnePlus 12", "Motorola Moto G54", "Nothing Phone (2a)", "Realme 12 Pro", "Honor Magic6 Pro", "Vivo V30", "Sony Xperia 10 V", "HMD Nokia G42", "Fairphone 5", "Lenovo Legion Y70", "ZTE Axon 40 Ultra", "TCL 50 Pro NxtPaper", "Tecno Camon 30", "Infinix Zero 30", "Asus ROG Phone 9 Pro", "Google Pixel Fold"]) assert.ok(p.some(x => x.name.startsWith(n + " (")), n);
    assert.equal(new Set(p.map(x => x.name)).size, p.length);
    assert.ok(EXTRA_VIEWPORTS.every(d => d.width > 300 && d.height > d.width * 0.8));
});

test("devices after Normal are sorted alphabetically (numbers as numbers, case-insensitive)", () => {
    const p = buildViewportPresets(lib).slice(1);
    const labels = p.map(x => x.name.replace(/ \(\d+×\d+\)$/, ""));
    const sorted = [...labels].sort((a, b) => a.localeCompare(b, "en", { numeric: true, sensitivity: "base" }));
    assert.deepEqual(labels, sorted);
    assert.ok(labels.indexOf("Apple iPhone 8 Plus") < labels.indexOf("Apple iPhone 15"));
});
