// Device presets of the HTML preview. Sizes are CSS viewport sizes in px (what a mail client in the phone's browser or
// mail app lays out against), not physical pixels. The `device-sizes` package gives physical pixels / scale, which is
// wrong for several models (e.g. iPhone 6-8 Plus are 414x736, not 360x640; Pixel 7 is 412x915), so corrections are
// applied by name and the missing recent iPhones, iPads, Pixels and Galaxy models are added. Pure logic, no Vue.

export type ViewportPreset = { name: string; fill?: boolean; width?: number; height?: number };

type Raw = { brand: string; name: string; width: number; height: number };

/** Corrections for entries of the `device-sizes` package, key = `${brand} ${name}`. */
export const VIEWPORT_CORRECTIONS: Record<string, [number, number]> = {
    "Apple iPhone 8 Plus": [414, 736],
    "Apple iPhone 7 Plus": [414, 736],
    "Apple iPhone 6S Plus": [414, 736],
    "Apple iPhone 6 Plus": [414, 736],
    "Google Google Pixel 7": [412, 915],
    "Samsung Samsung Galaxy S22 Ultra 5G": [384, 824],
    "Samsung Samsung Galaxy A53 5G": [412, 915],
    "Xiaomi Xiaomi Redmi Note 9 Pro": [393, 851],
    "Vivo vivo X90 Pro+": [360, 800],
};

export const EXTRA_VIEWPORTS: Raw[] = [
    // Apple iPhone
    { brand: "Apple", name: "iPhone 16", width: 393, height: 852 },
    { brand: "Apple", name: "iPhone 16 Plus", width: 430, height: 932 },
    { brand: "Apple", name: "iPhone 16 Pro", width: 402, height: 874 },
    { brand: "Apple", name: "iPhone 16 Pro Max", width: 440, height: 956 },
    { brand: "Apple", name: "iPhone 16e", width: 390, height: 844 },
    { brand: "Apple", name: "iPhone 17", width: 402, height: 874 },
    { brand: "Apple", name: "iPhone Air", width: 420, height: 912 },
    { brand: "Apple", name: "iPhone 17 Pro", width: 402, height: 874 },
    { brand: "Apple", name: "iPhone 17 Pro Max", width: 440, height: 956 },
    // Apple iPad
    { brand: "Apple", name: "iPad (10th gen)", width: 820, height: 1180 },
    { brand: "Apple", name: "iPad mini (7th gen)", width: 744, height: 1133 },
    { brand: "Apple", name: "iPad Air 11\" (M2)", width: 820, height: 1180 },
    { brand: "Apple", name: "iPad Air 13\" (M2)", width: 1024, height: 1366 },
    { brand: "Apple", name: "iPad Pro 11\" (M4)", width: 834, height: 1210 },
    { brand: "Apple", name: "iPad Pro 13\" (M4)", width: 1032, height: 1376 },
    // Google Pixel
    { brand: "Google", name: "Pixel 4a", width: 393, height: 851 },
    { brand: "Google", name: "Pixel 5", width: 393, height: 851 },
    { brand: "Google", name: "Pixel 6", width: 412, height: 915 },
    { brand: "Google", name: "Pixel 6 Pro", width: 412, height: 892 },
    { brand: "Google", name: "Pixel 6a", width: 412, height: 915 },
    { brand: "Google", name: "Pixel 7 Pro", width: 412, height: 892 },
    { brand: "Google", name: "Pixel 7a", width: 412, height: 915 },
    { brand: "Google", name: "Pixel 8", width: 412, height: 915 },
    { brand: "Google", name: "Pixel 8 Pro", width: 448, height: 998 },
    { brand: "Google", name: "Pixel 8a", width: 412, height: 915 },
    { brand: "Google", name: "Pixel 9", width: 412, height: 923 },
    { brand: "Google", name: "Pixel 9 Pro", width: 412, height: 923 },
    { brand: "Google", name: "Pixel 9 Pro XL", width: 448, height: 998 },
    { brand: "Google", name: "Pixel 9a", width: 412, height: 923 },
    { brand: "Google", name: "Pixel 10", width: 412, height: 923 },
    // Samsung Galaxy
    { brand: "Samsung", name: "Galaxy S20", width: 360, height: 800 },
    { brand: "Samsung", name: "Galaxy S21", width: 360, height: 800 },
    { brand: "Samsung", name: "Galaxy S21+", width: 384, height: 854 },
    { brand: "Samsung", name: "Galaxy S21 Ultra", width: 384, height: 854 },
    { brand: "Samsung", name: "Galaxy S22", width: 360, height: 780 },
    { brand: "Samsung", name: "Galaxy S22+", width: 384, height: 832 },
    { brand: "Samsung", name: "Galaxy S23", width: 360, height: 780 },
    { brand: "Samsung", name: "Galaxy S23+", width: 384, height: 832 },
    { brand: "Samsung", name: "Galaxy S23 Ultra", width: 384, height: 824 },
    { brand: "Samsung", name: "Galaxy S24", width: 384, height: 832 },
    { brand: "Samsung", name: "Galaxy S24+", width: 384, height: 832 },
    { brand: "Samsung", name: "Galaxy S24 Ultra", width: 384, height: 824 },
    { brand: "Samsung", name: "Galaxy S25", width: 384, height: 832 },
    { brand: "Samsung", name: "Galaxy S25+", width: 384, height: 832 },
    { brand: "Samsung", name: "Galaxy S25 Ultra", width: 384, height: 824 },
    { brand: "Samsung", name: "Galaxy A14", width: 412, height: 915 },
    { brand: "Samsung", name: "Galaxy A15", width: 412, height: 915 },
    { brand: "Samsung", name: "Galaxy A34", width: 412, height: 915 },
    { brand: "Samsung", name: "Galaxy A54", width: 412, height: 915 },
    { brand: "Samsung", name: "Galaxy A55", width: 412, height: 915 },
    { brand: "Samsung", name: "Galaxy Tab S9", width: 800, height: 1280 },
    { brand: "Samsung", name: "Galaxy Tab A9+", width: 800, height: 1340 },
];

type LibDevice = { brand: string; name: string; width: number; height: number; scale: number };

/** Builds the selectable list: "Normal" (fill) first, then the corrected library devices and the extras, sorted by brand and name. */
export function buildViewportPresets(library: LibDevice[]): ViewportPreset[] {
    const byName = new Map<string, Raw>();
    for (const d of library) {
        const key = `${d.brand} ${d.name}`;
        const fix = VIEWPORT_CORRECTIONS[key];
        byName.set(key, { brand: d.brand, name: d.name, width: fix ? fix[0] : Math.round(d.width / d.scale), height: fix ? fix[1] : Math.round(d.height / d.scale) });
    }
    for (const e of EXTRA_VIEWPORTS) byName.set(`${e.brand} ${e.name}`, e);
    const items = [...byName.values()].map(d => ({
        name: `${d.name.toLowerCase().startsWith(d.brand.toLowerCase()) ? d.name : d.brand + ' ' + d.name} (${d.width}×${d.height})`, fill: false, width: d.width, height: d.height,
    }));
    return [{ name: "Normal", fill: true }, ...items];
}
