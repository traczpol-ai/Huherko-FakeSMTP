// Host page of the message preview (public/preview-frame.html). A srcdoc frame inherits the Content-Security-Policy of the page
// that contains it, so the message sits in a page of its own whose policy allows the inline styles of the message (and remote
// images when an administrator switched the sanitiser off). The panel itself needs neither.
// The host runs no script and holds nothing but the inner frame; the message stays in that inner frame, which has an opaque origin.

/** Address of the host page. `remote` asks the server for the policy that lets the message load remote images, styles and fonts. */
export function previewHostUrl(remote: boolean): string {
    return remote ? "./preview-frame.html?remote=1" : "./preview-frame.html";
}

/**
 * Puts the message into the host page. Returns false while the host with the wanted policy has not been loaded yet; the load
 * event of the host calls this again. The address is compared, because the old host stays for a moment when the policy changes.
 */
export function showInPreviewHost(host: HTMLIFrameElement | undefined, html: string, colorScheme: "light" | "dark", remote: boolean): boolean {
    const doc = host?.contentDocument;
    const inner = doc?.querySelector<HTMLIFrameElement>("iframe#message");
    if (!doc || !inner || doc.readyState !== "complete" || (doc.location.search === "?remote=1") !== remote) return false;
    // Same scheme on both sides of each frame border, otherwise the browser paints an opaque background.
    doc.documentElement.style.colorScheme = colorScheme;
    if (inner.srcdoc !== html) inner.srcdoc = html; // setting the same value would load the message again
    return true;
}
