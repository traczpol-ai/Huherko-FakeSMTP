// ADR-085: colour scheme of the HTML message preview, chosen per message in the viewer; another message starts on "auto" again.
// Pure logic without Vue imports so that node:test can run it in CI.
//
//  auto        follow the UI theme; invert a light-only message in dark mode only if the global option
//              "Invert colours" (ADR-049, class no-preview-invert on <html>) is on
//  auto-force  follow the UI theme; always invert a light-only message in dark mode
//  light       show the message as sent (no inversion, light colour scheme)
//  dark        dark colours even in a light UI; light-only messages are inverted

export type PreviewColorScheme = "auto" | "auto-force" | "light" | "dark";

export const PREVIEW_COLOR_SCHEMES: { value: PreviewColorScheme; label: string }[] = [
    { value: "auto", label: "Auto" },
    { value: "auto-force", label: "Auto (force dark)" },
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
        "preview-force-invert": scheme === "dark" || (scheme === "auto-force" && uiIsDark),
    };
}

/** True when a dark preview is shown for a message that has no dark mode of its own, so colours are inverted. */
export function darkModeForced(scheme: PreviewColorScheme, uiIsDark: boolean, emailSupportsDarkMode: boolean): boolean {
    return !emailSupportsDarkMode && previewFrameClasses(scheme, uiIsDark)["preview-force-invert"];
}
