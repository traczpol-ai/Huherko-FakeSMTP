// Device presets of the HTML preview. Sizes are CSS viewport sizes in px (what a mail client in the phone's browser or
// mail app lays out against), not physical pixels. The `device-sizes` package gives physical pixels / scale, which is
// wrong for several models (e.g. iPhone 6-8 Plus are 414x736, not 360x640; Pixel 7 is 412x915), so corrections are
// applied by name and the missing recent iPhones, iPads, Pixels and Galaxy, Xiaomi/Redmi/POCO, Oppo and Huawei models are added (approximate, see ADR-087). Pure logic, no Vue.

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
    // Xiaomi (Xiaomi, Redmi, POCO)
    { brand: "Xiaomi", name: "Xiaomi 12", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Xiaomi 13", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Xiaomi 13 Pro", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Xiaomi 14", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Xiaomi 14 Ultra", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Xiaomi 15", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Xiaomi 15 Ultra", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Redmi A3", width: 360, height: 800 },
    { brand: "Xiaomi", name: "Redmi 12", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Redmi Note 10", width: 393, height: 851 },
    { brand: "Xiaomi", name: "Redmi Note 11", width: 393, height: 851 },
    { brand: "Xiaomi", name: "Redmi Note 12", width: 393, height: 851 },
    { brand: "Xiaomi", name: "Redmi Note 12 Pro", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Redmi Note 13", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Redmi Note 13 Pro", width: 393, height: 873 },
    { brand: "Xiaomi", name: "Redmi Note 14 Pro", width: 393, height: 873 },
    { brand: "Xiaomi", name: "POCO C65", width: 360, height: 800 },
    { brand: "Xiaomi", name: "POCO M6", width: 393, height: 873 },
    { brand: "Xiaomi", name: "POCO X5 Pro", width: 393, height: 873 },
    { brand: "Xiaomi", name: "POCO X6 Pro", width: 393, height: 873 },
    { brand: "Xiaomi", name: "POCO F5", width: 393, height: 873 },
    { brand: "Xiaomi", name: "POCO F6", width: 393, height: 873 },
    // Oppo (Find, Reno, A)
    { brand: "Oppo", name: "Find X5 Pro", width: 412, height: 915 },
    { brand: "Oppo", name: "Find X7 Ultra", width: 412, height: 915 },
    { brand: "Oppo", name: "Find X8", width: 412, height: 915 },
    { brand: "Oppo", name: "Find X8 Pro", width: 412, height: 915 },
    { brand: "Oppo", name: "Reno 8", width: 393, height: 873 },
    { brand: "Oppo", name: "Reno 10", width: 393, height: 873 },
    { brand: "Oppo", name: "Reno 11", width: 393, height: 873 },
    { brand: "Oppo", name: "Reno 12", width: 393, height: 873 },
    { brand: "Oppo", name: "A38", width: 360, height: 806 },
    { brand: "Oppo", name: "A57", width: 360, height: 806 },
    { brand: "Oppo", name: "A78", width: 393, height: 873 },
    { brand: "Oppo", name: "A98", width: 393, height: 873 },
    // Huawei (P, Mate, Nova)
    { brand: "Huawei", name: "P30", width: 360, height: 780 },
    { brand: "Huawei", name: "P40", width: 360, height: 780 },
    { brand: "Huawei", name: "P50 Pro", width: 392, height: 862 },
    { brand: "Huawei", name: "P60 Pro", width: 390, height: 860 },
    { brand: "Huawei", name: "Pura 70 Pro", width: 390, height: 880 },
    { brand: "Huawei", name: "Mate 40 Pro", width: 392, height: 808 },
    { brand: "Huawei", name: "Mate 50 Pro", width: 392, height: 847 },
    { brand: "Huawei", name: "Mate 60 Pro", width: 390, height: 841 },
    { brand: "Huawei", name: "Nova 9", width: 360, height: 780 },
    { brand: "Huawei", name: "Nova 11", width: 360, height: 780 },
    { brand: "Huawei", name: "Nova 12", width: 360, height: 780 },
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
