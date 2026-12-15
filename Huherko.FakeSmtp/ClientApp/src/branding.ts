// Etap 16 (ADR-044): nazwa produktu i odnośniki w jednym miejscu.
// Huherko FakeSMTP jest oparty na smtp4dev (licencja BSD 3-Clause). Nazwy smtp4dev
// i jego autorów używamy tylko w atrybucji, nie do promowania tej wersji.
import { reactive } from "vue";
import { defaultProductName, documentTitleFor, resolveBranding, loadCachedBranding, storeCachedBranding, PublicBranding } from "./brandingRules";

export { defaultProductName, documentTitleFor };
export type { PublicBranding };

const repositoryUrl = "https://github.com/traczpol-ai/Huherko-FakeSMTP";

/**
 * Reaktywne, bo administrator może po instalacji nadać instancji własną nazwę i logo (ADR-071).
 * Atrybucja smtp4dev, licencja i adresy projektu poniżej nie zależą od tego ustawienia.
 */
// Start z ostatnio zapisanego brandingu (localStorage), by odświeżenie nie pokazywało na chwilę nazwy domyślnej.
const cached = loadCachedBranding(typeof window !== "undefined" ? window.localStorage : null);

export const branding = reactive({
    productName: cached?.productName ?? defaultProductName,
    /** Nazwa instancji została ustawiona przez administratora (zamiast domyślnej). */
    isCustomName: cached?.isCustomName ?? false,
    /** Adres własnego logo (względny, z numerem wersji) albo null, gdy używane jest logo domyślne. */
    logoUrl: (cached?.logoUrl ?? null) as string | null,
    repositoryUrl,
    helpUrl: `${repositoryUrl}/blob/master/docs/README.md`,
    issuesUrl: `${repositoryUrl}/issues`,
    licenseUrl: `${repositoryUrl}/blob/master/LICENSE.md`,
    upstreamName: "smtp4dev",
    upstreamUrl: "https://github.com/rnwood/smtp4dev",
    upstreamLicense: "BSD 3-Clause",
    upstreamCopyright: "Copyright (c) 2009-2018, smtp4dev project contributors",
});

/** Przenosi branding z serwera do stanu aplikacji i tytułu karty. */
export function applyBranding(value: PublicBranding | null | undefined) {
    const next = resolveBranding(value);
    branding.productName = next.productName;
    branding.isCustomName = next.isCustomName;
    branding.logoUrl = next.logoUrl;
    if (typeof window !== "undefined") {
        storeCachedBranding(window.localStorage, value);
    }
    if (typeof document !== "undefined") {
        document.title = next.productName;
    }
}

export default branding;
