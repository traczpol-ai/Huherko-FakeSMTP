// Persisted splitter widths. splitpanes v4 emits { panes: [{ size }] } (not an array as v2 did).
export function paneSizeFromEvent(event: any): number | null {
    const size = Array.isArray(event) ? event[0]?.size : event?.panes?.[0]?.size;
    return typeof size === "number" && Number.isFinite(size) && size > 0 && size < 100 ? size : null;
}

export function loadPaneSize(storage: Pick<Storage, "getItem">, key: string, fallback: number): number {
    const raw = storage.getItem(key);
    const value = raw === null || raw.trim() === "" ? NaN : Number(raw);
    return Number.isFinite(value) && value > 0 && value < 100 ? value : fallback;
}

export function savePaneSize(storage: Pick<Storage, "setItem">, key: string, event: any): void {
    const size = paneSizeFromEvent(event);
    if (size !== null) {
        storage.setItem(key, size.toString());
    }
}
