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
    // OnePlus
    { brand: "OnePlus", name: "11", width: 412, height: 915 },
    { brand: "OnePlus", name: "12", width: 412, height: 915 },
    { brand: "OnePlus", name: "12R", width: 412, height: 915 },
    { brand: "OnePlus", name: "13", width: 412, height: 915 },
    { brand: "OnePlus", name: "Nord 3", width: 412, height: 915 },
    { brand: "OnePlus", name: "Nord 4", width: 412, height: 915 },
    { brand: "OnePlus", name: "Nord CE4", width: 393, height: 873 },
    // Motorola
    { brand: "Motorola", name: "Moto G24", width: 360, height: 800 },
    { brand: "Motorola", name: "Moto G34", width: 360, height: 800 },
    { brand: "Motorola", name: "Moto G54", width: 393, height: 873 },
    { brand: "Motorola", name: "Moto G84", width: 393, height: 873 },
    { brand: "Motorola", name: "Edge 40", width: 393, height: 873 },
    { brand: "Motorola", name: "Edge 50 Fusion", width: 393, height: 873 },
    { brand: "Motorola", name: "Edge 50 Pro", width: 393, height: 873 },
    // Nothing
    { brand: "Nothing", name: "Phone (1)", width: 393, height: 873 },
    { brand: "Nothing", name: "Phone (2)", width: 412, height: 915 },
    { brand: "Nothing", name: "Phone (2a)", width: 412, height: 915 },
    { brand: "Nothing", name: "Phone (3a)", width: 412, height: 915 },
    { brand: "Nothing", name: "CMF Phone 1", width: 393, height: 873 },
    // Realme
    { brand: "Realme", name: "C55", width: 360, height: 800 },
    { brand: "Realme", name: "Note 50", width: 360, height: 800 },
    { brand: "Realme", name: "11 Pro", width: 393, height: 873 },
    { brand: "Realme", name: "12 Pro", width: 393, height: 873 },
    { brand: "Realme", name: "13 Pro", width: 393, height: 873 },
    { brand: "Realme", name: "GT 6", width: 412, height: 915 },
    // Honor
    { brand: "Honor", name: "X8b", width: 393, height: 873 },
    { brand: "Honor", name: "90", width: 393, height: 873 },
    { brand: "Honor", name: "200", width: 393, height: 873 },
    { brand: "Honor", name: "Magic5 Lite", width: 393, height: 873 },
    { brand: "Honor", name: "Magic6 Pro", width: 412, height: 915 },
    // Vivo
    { brand: "Vivo", name: "Y36", width: 360, height: 806 },
    { brand: "Vivo", name: "V29", width: 393, height: 873 },
    { brand: "Vivo", name: "V30", width: 393, height: 873 },
    { brand: "Vivo", name: "X100 Pro", width: 393, height: 873 },
    // Sony
    { brand: "Sony", name: "Xperia 10 V", width: 360, height: 840 },
    { brand: "Sony", name: "Xperia 5 V", width: 360, height: 840 },
    { brand: "Sony", name: "Xperia 1 V", width: 411, height: 960 },
    // HMD
    { brand: "HMD", name: "Nokia G42", width: 360, height: 806 },
    { brand: "HMD", name: "Nokia X30", width: 393, height: 873 },
    { brand: "HMD", name: "Pulse", width: 360, height: 806 },
    { brand: "HMD", name: "Skyline", width: 393, height: 873 },
    // Fairphone
    { brand: "Fairphone", name: "Fairphone 4", width: 393, height: 851 },
    { brand: "Fairphone", name: "Fairphone 5", width: 393, height: 873 },
    // Google (more)
    { brand: "Google", name: "Pixel Fold", width: 841, height: 701 },
    { brand: "Google", name: "Pixel 9 Pro Fold", width: 960, height: 1040 },
    // Lenovo (more)
    { brand: "Lenovo", name: "Tab M10 (3rd gen)", width: 800, height: 1280 },
    { brand: "Lenovo", name: "Tab P12", width: 800, height: 1280 },
    { brand: "Lenovo", name: "Legion Y70", width: 412, height: 915 },
    // ZTE (more)
    { brand: "ZTE", name: "Blade A54", width: 360, height: 800 },
    { brand: "ZTE", name: "Blade V50", width: 393, height: 873 },
    { brand: "ZTE", name: "Axon 40 Ultra", width: 393, height: 873 },
    { brand: "ZTE", name: "nubia Z60 Ultra", width: 393, height: 873 },
    // TCL (more)
    { brand: "TCL", name: "30 SE", width: 360, height: 800 },
    { brand: "TCL", name: "40 SE", width: 360, height: 800 },
    { brand: "TCL", name: "50 Pro NxtPaper", width: 393, height: 873 },
    { brand: "TCL", name: "NxtPaper 11", width: 800, height: 1280 },
    // Tecno (more)
    { brand: "Tecno", name: "Spark 10", width: 360, height: 800 },
    { brand: "Tecno", name: "Camon 30", width: 393, height: 873 },
    { brand: "Tecno", name: "Phantom V Fold", width: 393, height: 873 },
    // Infinix (more)
    { brand: "Infinix", name: "Hot 40", width: 360, height: 800 },
    { brand: "Infinix", name: "Note 40 Pro", width: 393, height: 873 },
    { brand: "Infinix", name: "Zero 30", width: 393, height: 873 },
    // Asus (more)
    { brand: "Asus", name: "Zenfone 10", width: 393, height: 873 },
    { brand: "Asus", name: "Zenfone 11 Ultra", width: 393, height: 873 },
    { brand: "Asus", name: "ROG Phone 8", width: 393, height: 873 },
    { brand: "Asus", name: "ROG Phone 9 Pro", width: 393, height: 873 },
    // Samsung (more)
    { brand: "Samsung", name: "Galaxy Z Flip6 (cover closed)", width: 360, height: 380 },
    { brand: "Samsung", name: "Galaxy Z Flip6", width: 412, height: 914 },
    { brand: "Samsung", name: "Galaxy Z Fold6 (cover)", width: 360, height: 830 },
    { brand: "Samsung", name: "Galaxy Z Fold6", width: 882, height: 1104 },
    // Oppo (more)
    { brand: "Oppo", name: "Find N3 Flip", width: 412, height: 915 },
    // Xiaomi (more)
    { brand: "Xiaomi", name: "Mix Flip", width: 412, height: 915 },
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
    const label = (d: Raw) => d.name.toLowerCase().startsWith(d.brand.toLowerCase()) ? d.name : d.brand + ' ' + d.name;
    // Alphabetical by the displayed name, digits compared as numbers (iPhone 8 before iPhone 15), case-insensitive.
    const items = [...byName.values()]
        .sort((a, b) => label(a).localeCompare(label(b), "en", { numeric: true, sensitivity: "base" }))
        .map(d => ({ name: `${label(d)} (${d.width}×${d.height})`, fill: false, width: d.width, height: d.height }));
    return [{ name: "Normal", fill: true }, ...items];
}
