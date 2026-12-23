/** Pure rules of the API browser, kept apart from the component so that they can be unit-tested. */

/**
 * Bodies of these endpoints can hold passwords, tokens or scripts, so they never go to the history, to saved requests or
 * into the examples: accounts and sign-in, users (temporary passwords), relay rules (password of the target server),
 * certificates and the server settings.
 */
export const sensitivePath = /\/api\/(?:[^/?]+\/)*(account|password|reset-password|tokens?|api-tokens|login|passkeys|entra|users|legacy-users|relay-rules|tls-certificate|server)(?![\w-])/i;

const secretKey = /pass(word|phrase|wd)?|secret|token|credential|private.?key|api.?key|authorization|cookie/i;

export function isSensitivePath(path: string): boolean {
    return sensitivePath.test(path);
}

function hasSecret(value: unknown): boolean {
    if (Array.isArray(value)) { return value.some(hasSecret); }
    if (value === null || typeof value !== "object") { return false; }
    return Object.entries(value).some(([key, v]) => (secretKey.test(key) && v !== null && v !== "" && typeof v !== "boolean") || hasSecret(v));
}

/** The second line of defence next to the path: a body with a field that looks like a secret is not kept either. */
export function mayKeepBody(path: string, body: string | null | undefined): boolean {
    if (!body?.trim()) { return true; }
    if (isSensitivePath(path)) { return false; }
    try { return !hasSecret(JSON.parse(body)); } catch { return false; }
}

export interface UrlParam { name: string; }

/** Builds a relative URL ("api/...") for an operation; returns null for anything that could leave this server or is incomplete. */
export function buildRelativeUrl(path: string, pathParams: UrlParam[], queryParams: UrlParam[], pathValues: Record<string, string>, queryValues: Record<string, string>): string | null {
    let result = path;
    for (const p of pathParams) {
        const v = (pathValues[p.name] ?? "").trim();
        if (!v) { return null; }
        result = result.split("{" + p.name + "}").join(encodeURIComponent(v));
    }
    if (!/^\/api\/[\w\-./%]*$/.test(result) || result.includes("..")) { return null; }
    const query = new URLSearchParams();
    for (const p of queryParams) {
        const v = (queryValues[p.name] ?? "").trim();
        if (v) { query.set(p.name, v); }
    }
    const qs = query.toString();
    return result.replace(/^\//, "") + (qs ? "?" + qs : "");
}

export const TOKEN_PLACEHOLDER = "fakesmtp_YOUR_API_TOKEN";

export type SnippetLanguage = "curl" | "powershell" | "python" | "javascript" | "csharp";

export const snippetLanguages: { id: SnippetLanguage; label: string }[] = [
    { id: "curl", label: "curl" },
    { id: "powershell", label: "PowerShell" },
    { id: "python", label: "Python (requests)" },
    { id: "javascript", label: "JavaScript (fetch)" },
    { id: "csharp", label: "C# (HttpClient)" },
];

export interface SnippetRequest {
    method: string;
    /** Absolute URL of this server. */
    url: string;
    /** JSON body text; ignored for GET/HEAD and for sensitive endpoints. */
    body?: string;
}

const sq = (v: string) => "'" + v.replace(/'/g, "'\\''") + "'";
const psq = (v: string) => "'" + v.replace(/'/g, "''") + "'";
const jsq = (v: string) => JSON.stringify(v);
const csq = (v: string) => "\"" + v.replace(/\\/g, "\\\\").replace(/"/g, "\\\"").replace(/\r/g, "\\r").replace(/\n/g, "\\n") + "\"";

/**
 * Ready-to-copy requests for external systems. They authenticate with an API token (never with the browser session) and
 * always use TOKEN_PLACEHOLDER, so no real secret is generated into the text. Bodies of sensitive endpoints are left out.
 */
export function buildSnippet(lang: SnippetLanguage, req: SnippetRequest): string {
    const method = req.method.toUpperCase();
    const hasBody = !["GET", "HEAD"].includes(method) && !!req.body?.trim() && !isSensitivePath(req.url);
    const body = hasBody ? req.body!.trim() : "";
    switch (lang) {
        case "curl":
            return [`curl -X ${method} ${sq(req.url)}`, `  -H ${sq("Authorization: Bearer " + TOKEN_PLACEHOLDER)}`, ...(hasBody ? [`  -H 'Content-Type: application/json'`, `  --data ${sq(body)}`] : [])].join(" \\\n");
        case "powershell":
            return [
                `$headers = @{ Authorization = ${psq("Bearer " + TOKEN_PLACEHOLDER)} }`,
                ...(hasBody ? [`$body = @'\n${body}\n'@`] : []),
                `Invoke-RestMethod -Method ${method} -Uri ${psq(req.url)} -Headers $headers` + (hasBody ? " -ContentType 'application/json' -Body $body" : ""),
            ].join("\n");
        case "python":
            return [
                "import requests", "",
                `headers = {"Authorization": ${jsq("Bearer " + TOKEN_PLACEHOLDER)}}`,
                ...(hasBody ? [`data = ${jsq(body)}`, `headers["Content-Type"] = "application/json"`] : []),
                `response = requests.request(${jsq(method)}, ${jsq(req.url)}, headers=headers${hasBody ? ", data=data" : ""}, timeout=30)`,
                "response.raise_for_status()", "print(response.text)",
            ].join("\n");
        case "javascript":
            return [
                `const response = await fetch(${jsq(req.url)}, {`,
                `  method: ${jsq(method)},`,
                `  headers: { Authorization: ${jsq("Bearer " + TOKEN_PLACEHOLDER)}${hasBody ? ', "Content-Type": "application/json"' : ""} },`,
                ...(hasBody ? [`  body: ${jsq(body)},`] : []),
                "});", "if (!response.ok) throw new Error(`HTTP ${response.status}`);", "console.log(await response.text());",
            ].join("\n");
        case "csharp":
            return [
                `using var client = new HttpClient();`,
                `using var request = new HttpRequestMessage(new HttpMethod(${csq(method)}), ${csq(req.url)});`,
                `request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ${csq(TOKEN_PLACEHOLDER)});`,
                ...(hasBody ? [`request.Content = new StringContent(${csq(body)}, System.Text.Encoding.UTF8, "application/json");`] : []),
                `using var response = await client.SendAsync(request);`,
                `response.EnsureSuccessStatusCode();`,
                `Console.WriteLine(await response.Content.ReadAsStringAsync());`,
            ].join("\n");
    }
}
