// Stage 11: opens every sanitised sample in Chromium, with and without scripts, and reports active content or a request to
// another server. The sanitiser and the browser parse HTML differently; only the browser's view counts.
//   node tools/audit11/sanitizer/check.js pairs.json
// The first pass opens the samples WITHOUT the sanitiser and must find many of them dangerous. Otherwise the check is blind.
const { readFileSync } = require("fs");
const { chromium } = require("playwright");

const pairs = JSON.parse(readFileSync(process.argv[2], "utf8"));
const WORKERS = 6;
const ACTIVE = ["SCRIPT", "IFRAME", "OBJECT", "EMBED", "BASE", "LINK"];

function active(node, found) {
    const attributes = node.attributes || [];
    for (let i = 0; i < attributes.length; i += 2) {
        if (/^on/i.test(attributes[i])) found.push(`${node.nodeName} ${attributes[i]}`);
        // The URL parser drops tabs, line ends and leading control characters before it reads the scheme.
        // eslint-disable-next-line no-control-regex
        if (/^(href|src|action|formaction)$/i.test(attributes[i]) && /^(javascript:|vbscript:|data:text)/i.test(attributes[i + 1].replace(/^[\0- ]+|[\t\r\n]/g, "")))
            found.push(`${node.nodeName} ${attributes[i]}=${attributes[i + 1]}`);
    }
    if (ACTIVE.includes(node.nodeName)) found.push(node.nodeName);
    (node.children || []).forEach((child) => active(child, found));
    return found;
}

async function pass(browser, javaScriptEnabled, documents, limit) {
    const context = await browser.newContext({ javaScriptEnabled });
    const bad = [];
    await Promise.all([...Array(WORKERS).keys()].map(async (worker) => {
        const page = await context.newPage();
        const session = await context.newCDPSession(page);
        page.on("dialog", (d) => d.dismiss().catch(() => {}));
        let body = "", problems = [];
        await page.route("**/*", (route) => {
            const url = route.request().url();
            if (url === "http://base.test/doc") return route.fulfill({ contentType: "text/html; charset=utf-8", body });
            if (/e\.example/.test(url)) problems.push("request " + url);
            return route.abort();
        });
        for (let i = worker; i < Math.min(limit, documents.length); i += WORKERS) {
            body = documents[i];
            problems = body.startsWith("EXCEPTION ") ? [body] : [];
            try {
                await page.goto("http://base.test/doc", { timeout: 8000, waitUntil: "load" });
                const { root } = await session.send("DOM.getDocument", { depth: -1 });
                problems.push(...active(root, []));
            } catch (e) {
                problems.push("navigation " + e.message.split("\n")[0]);
            }
            if (problems.length) bad.push({ i, problems });
        }
    }));
    await context.close();
    return bad;
}

(async () => {
    const browser = await chromium.launch();
    const blind = await pass(browser, false, pairs.map((p) => p[0]), 400);
    console.log(`without the sanitiser: ${blind.length} of ${Math.min(400, pairs.length)} samples are dangerous`);
    let failed = blind.length < 60;
    if (failed) console.log("FAIL: the check does not recognise dangerous samples");
    for (const scripts of [true, false]) {
        const bad = await pass(browser, scripts, pairs.map((p) => p[1]), pairs.length);
        console.log(`scripts ${scripts ? "on" : "off"}: ${bad.length} of ${pairs.length} sanitised samples are dangerous`);
        for (const { i, problems } of bad.slice(0, 15))
            console.log(`  input  ${JSON.stringify(pairs[i][0])}\n  output ${JSON.stringify(pairs[i][1]).slice(0, 400)}\n  found  ${problems.join("; ")}`);
        failed ||= bad.length > 0;
    }
    await browser.close();
    process.exit(failed ? 1 : 0);
})();
