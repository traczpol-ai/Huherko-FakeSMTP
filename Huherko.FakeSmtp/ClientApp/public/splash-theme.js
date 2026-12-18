// Same storage key and semantics as ClientSettingsManager (darkMode: dark | light | follow, lightTheme: cream | white).
(function () {
    var root = document.documentElement;
    var stored = null;
    try { stored = JSON.parse(window.localStorage.getItem("fakesmtp-client-settings")); } catch (e) { /* storage unavailable or invalid JSON: keep defaults */ }
    var mode = (stored && stored.darkMode) || "follow";
    var dark = mode === "dark" ||
        (mode !== "light" && !!window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches);
    if (dark) root.classList.add("dark");
    if (stored && stored.lightTheme === "white") root.classList.add("theme-white");
})();
