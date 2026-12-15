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

/** Klucz pamięci podręcznej brandingu; odczytuje go też skrypt startowy w index.html (musi się zgadzać). */
export const brandingCacheKey = "fakesmtp-branding";

interface CacheStorage {
    getItem(key: string): string | null;
    setItem(key: string, value: string): void;
}

/**
 * Ostatnio zapisany branding, czytany synchronicznie przy starcie, żeby po odświeżeniu nie mignęła nazwa domyślna.
 * Brak albo uszkodzony zapis daje null (wtedy obowiązuje branding domyślny).
 */
export function loadCachedBranding(storage: CacheStorage | null | undefined): { productName: string; isCustomName: boolean; logoUrl: string | null } | null {
    try {
        const raw = storage?.getItem(brandingCacheKey);
        if (!raw) return null;
        const parsed = JSON.parse(raw);
        return parsed && typeof parsed === "object" ? resolveBranding(parsed) : null;
    } catch {
        return null;
    }
}

/** Zapisuje branding z serwera; błąd zapisu (tryb prywatny, pełny dysk) nie może psuć aplikacji. */
export function storeCachedBranding(storage: CacheStorage | null | undefined, value: PublicBranding | null | undefined): void {
    try {
        storage?.setItem(brandingCacheKey, JSON.stringify(resolveBranding(value)));
    } catch { /* pamięć podręczna jest opcjonalna */ }
}
