// Branding of the previous visit (same key as in brandingRules.ts): own name and logo from the first frame, without a flash of the default name.
(function () {
    var b = null;
    try { b = JSON.parse(window.localStorage.getItem("fakesmtp-branding")); } catch { /* storage unavailable or invalid JSON: keep defaults */ }
    if (!b || typeof b.productName !== "string" || !b.productName.trim()) return;
    document.title = b.productName;
    var logos = document.getElementById("splashlogos");
    if (!logos) return;
    if (b.logoUrl && typeof b.logoUrl === "string") {
        var img = document.createElement("img");
        img.src = b.logoUrl;
        img.alt = b.productName;
        img.style.maxHeight = "80px";
        logos.innerHTML = "";
        logos.appendChild(img);
    } else if (b.isCustomName) {
        var name = document.createElement("div");
        name.textContent = b.productName;
        name.style.cssText = "font-size: 28px; font-weight: 600;";
        logos.innerHTML = "";
        logos.appendChild(name);
    }
})();
