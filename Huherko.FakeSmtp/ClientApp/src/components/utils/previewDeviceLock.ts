// "Remember device" option of the HTML preview: while it is on, the chosen device stays when another message is opened.
// Kept in sessionStorage (this browser tab only) and cleared on sign-out, so it never outlives the session.
const KEY = "huherko.previewKeepDevice";

export function isPreviewDeviceKept(): boolean {
    try { return sessionStorage.getItem(KEY) === "1"; } catch { return false; }
}

export function setPreviewDeviceKept(keep: boolean): void {
    try { if (keep) sessionStorage.setItem(KEY, "1"); else sessionStorage.removeItem(KEY); } catch { /* storage unavailable */ }
}

/** Called on sign-out: unticks the option (the caller also clears the stored device). */
export function clearPreviewDeviceLock(): void {
    setPreviewDeviceKept(false);
}
