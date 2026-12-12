// Etap 16 (ADR-044): nazwa produktu i odnośniki w jednym miejscu.
// Huherko FakeSMTP jest oparty na smtp4dev (licencja BSD 3-Clause). Nazwy smtp4dev
// i jego autorów używamy tylko w atrybucji, nie do promowania tej wersji.
import { reactive } from "vue";

const repositoryUrl = "https://github.com/traczpol-ai/Huherko-FakeSMTP";

export const defaultProductName = "Huherko FakeSMTP";

/**
 * Reaktywne, bo administrator może po instalacji nadać instancji własną nazwę i logo (ADR-069).
 * Atrybucja smtp4dev, licencja i adresy projektu poniżej nie zależą od tego ustawienia.
 */
export const branding = reactive({
    productName: defaultProductName,
    /** Nazwa instancji została ustawiona przez administratora (zamiast domyślnej). */
    isCustomName: false,
    /** Adres własnego logo (względny, z numerem wersji) albo null, gdy używane jest logo domyślne. */
    logoUrl: null as string | null,
    repositoryUrl,
    helpUrl: `${repositoryUrl}/blob/master/docs/README.md`,
    issuesUrl: `${repositoryUrl}/issues`,
    licenseUrl: `${repositoryUrl}/blob/master/LICENSE.md`,
    upstreamName: "smtp4dev",
    upstreamUrl: "https://github.com/rnwood/smtp4dev",
    upstreamLicense: "BSD 3-Clause",
    upstreamCopyright: "Copyright (c) 2009-2018, smtp4dev project contributors",
});

export interface PublicBranding {
    productName?: string | null;
    isCustomName?: boolean;
    logoUrl?: string | null;
}

/** Tytuł karty przeglądarki dla nazwy instancji. */
export function documentTitleFor(name: string | null | undefined): string {
    const trimmed = (name ?? "").trim();
    return trimmed || defaultProductName;
}

/** Przenosi branding z serwera do stanu aplikacji i tytułu karty. */
export function applyBranding(value: PublicBranding | null | undefined) {
    const name = documentTitleFor(value?.productName);
    branding.productName = name;
    branding.isCustomName = !!value?.isCustomName && name !== defaultProductName;
    branding.logoUrl = value?.logoUrl || null;
    if (typeof document !== "undefined") {
        document.title = name;
    }
}

export default branding;
