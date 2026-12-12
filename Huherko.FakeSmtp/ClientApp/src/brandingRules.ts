// Czysta logika brandingu bez zależności od Vue (testowana przez `node --test`).
export const defaultProductName = "Huherko FakeSMTP";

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

/** Stan brandingu z odpowiedzi serwera; brak albo błędne dane dają branding domyślny. */
export function resolveBranding(value: PublicBranding | null | undefined): { productName: string; isCustomName: boolean; logoUrl: string | null } {
    const productName = documentTitleFor(value?.productName);
    return {
        productName,
        isCustomName: !!value?.isCustomName && productName !== defaultProductName,
        logoUrl: value?.logoUrl || null,
    };
}
