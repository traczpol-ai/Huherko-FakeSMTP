// Sends Content-Security-Policy violations to the server (CspReportController), also on plain HTTP: browsers send them by themselves only on HTTPS.
// The first script of the page, so that it sees the violations of all the rest.
// The server takes the reports next to this script, also for the pages in subfolders and with a base path.
var cspReportUrl = new URL("csp-report", document.currentScript.src).href;

document.addEventListener("securitypolicyviolation", function (event) {
    var report = {
        "csp-report": {
            "document-uri": event.documentURI,
            "effective-directive": event.effectiveDirective,
            "blocked-uri": event.blockedURI,
            "source-file": event.sourceFile
        }
    };
    fetch(cspReportUrl, {
        method: "POST",
        headers: { "Content-Type": "application/csp-report" },
        body: JSON.stringify(report),
        keepalive: true
    }).catch(function () { /* no connection: nothing to do */ });
});
