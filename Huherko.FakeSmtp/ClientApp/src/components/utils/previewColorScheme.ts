// ADR-085: colour scheme of the HTML message preview, chosen in the viewer and remembered in the client settings (the later owner decision replaced "reset to auto per message").
// Pure logic without Vue imports so that node:test can run it in CI.
//
//  auto        follow the UI theme; invert a light-only message in dark mode only if the global option
//              "Invert colours" (ADR-049, class no-preview-invert on <html>) is on
//  light       show the message as sent (no inversion, light colour scheme)
//  dark        dark colours even in a light UI; light-only messages are inverted

export type PreviewColorScheme = "auto" | "light" | "dark";

export const PREVIEW_COLOR_SCHEMES: { value: PreviewColorScheme; label: string }[] = [
    { value: "auto", label: "Auto" },
    { value: "light", label: "Light" },
    { value: "dark", label: "Dark" },
];

/** Whether the preview should be drawn in dark colours (drives the color-scheme meta override). */
export function previewIsDark(scheme: PreviewColorScheme, uiIsDark: boolean): boolean {
    switch (scheme) {
        case "light": return false;
        case "dark": return true;
        default: return uiIsDark;
    }
}

/**
 * CSS classes for the preview iframe. `preview-auto` keeps the old rule (invert only when the global option allows it),
 * `preview-force-invert` inverts whatever the global option says. A message with its own dark mode is never inverted
 * (the stylesheet excludes `.supports-dark-mode`).
 */
export function previewFrameClasses(scheme: PreviewColorScheme, uiIsDark: boolean): Record<string, boolean> {
    return {
        "preview-auto": scheme === "auto",
        "preview-force-invert": scheme === "dark",
    };
}

/**
 * `color-scheme` of the iframe element. Chrome evaluates `prefers-color-scheme` inside an iframe from it, so a message
 * with its own dark mode really switches for Light and Dark, also against the UI theme. Auto leaves it to the UI.
 */
export function previewFrameColorScheme(scheme: PreviewColorScheme): "light" | "dark" | undefined {
    return scheme === "auto" ? undefined : scheme;
}

/** True when a dark preview is shown for a message that has no dark mode of its own, so colours are inverted. */
export function darkModeForced(scheme: PreviewColorScheme, uiIsDark: boolean, emailSupportsDarkMode: boolean): boolean {
    return !emailSupportsDarkMode && previewFrameClasses(scheme, uiIsDark)["preview-force-invert"];
}

/**
 * Opaque background of the iframe element. The iframe document is transparent by default, so in the dark UI the dark
 * application background shone through: Light showed dark text on a dark background. Light (and Dark for a message
 * without its own dark mode, where the colours are inverted afterwards) therefore paints white explicitly; this is an
 * inline style, so it follows the dropdown at once without reloading the frame.
 */
export function previewFrameBackground(scheme: PreviewColorScheme, emailSupportsDarkMode: boolean): string | undefined {
    if (scheme === "light") return "#fff";
    if (scheme === "dark" && !emailSupportsDarkMode) return "#fff";
    return undefined;
}

/**
 * Device (screen format) of the preview. The choice is stored in the client settings and restored after a page refresh,
 * but opening another message shows "Normal" again. `lastMessageId` is the message that the preview showed last in this
 * page session (undefined right after a load): the stored device is kept for it (the first message after a refresh, or the
 * same message in another tab of the view); any other message resets it.
 */
export function previewDeviceForMessage(stored: string | undefined, names: string[], lastMessageId: string | undefined, messageId: string, keepDevice = false): string {
    // "Remember device" ticked: the chosen device stays for every message of the session.
    const keep = keepDevice || lastMessageId === undefined || lastMessageId === messageId;
    return keep && stored !== undefined && names.includes(stored) ? stored : "Normal";
}

/**
 * Pins the `prefers-color-scheme` media queries of a message stylesheet to the scheme shown in the preview.
 * Measured in Chromium: the `color-scheme` of the iframe element does NOT change `prefers-color-scheme` inside the frame,
 * which always follows the operating system, so in a dark OS an email with its own dark styles stayed dark although
 * Light was chosen (and Dark did nothing in a light OS). The queries matching the shown scheme become always true,
 * the others never.
 */
export function pinColorSchemeQueries(css: string, dark: boolean): string {
    const ALWAYS = "(min-width: 0px)", NEVER = "(prefers-color-scheme: no-preference)";
    return css.replace(/\(\s*prefers-color-scheme\s*:\s*(dark|light)\s*\)/gi, (_m, v: string) => (v.toLowerCase() === "dark") === dark ? ALWAYS : NEVER);
}
