<template>
    <div class="apib">
        <div class="apib-left">
            <div class="apib-head">
                <strong>API browser</strong>
                <helplink article="api-browser" />
            </div>
            <el-input v-model="filter" size="small" placeholder="Filter by path, method or summary" clearable id="apib-filter" />
            <el-alert v-if="loadError" type="error" show-icon :closable="false" :title="loadError" />
            <div class="apib-list" v-loading="loading">
                <div v-for="group in groups" :key="group.tag">
                    <div class="apib-tag">{{ group.tag }}</div>
                    <div v-for="op in group.operations" :key="op.id" class="apib-op" :class="{ active: selected && selected.id === op.id }" @click="select(op)">
                        <span class="apib-method" :class="op.method">{{ op.method.toUpperCase() }}</span>
                        <span class="apib-path">{{ op.path }}</span>
                    </div>
                </div>
            </div>
        </div>

        <div class="apib-main">
            <el-alert type="info" :closable="false" show-icon class="apib-note"
                      title="Requests are sent to this server only, with your current session. Nothing is sent to other hosts. Changing requests (POST, PUT, PATCH, DELETE) act on real data." />
            <div v-if="!selected" class="apib-hint">Choose an endpoint on the left, or open a saved request or history entry below.</div>
            <div v-else>
                <h3><span class="apib-method" :class="selected.method">{{ selected.method.toUpperCase() }}</span> {{ selected.path }}</h3>
                <div class="apib-summary">{{ selected.summary }}</div>
                <el-form label-position="top" size="small" @submit.prevent>
                    <el-form-item v-for="p in selected.pathParams" :key="'p' + p.name" :label="p.name + ' (path' + (p.required ? ', required' : '') + ')'">
                        <el-input v-model="pathValues[p.name]" :placeholder="p.description || p.name" />
                    </el-form-item>
                    <el-form-item v-for="p in selected.queryParams" :key="'q' + p.name" :label="p.name + ' (query' + (p.required ? ', required' : '') + ')'">
                        <el-input v-model="queryValues[p.name]" :placeholder="p.description || p.type" />
                    </el-form-item>
                    <el-form-item v-if="selected.hasBody && !selected.multipart" label="Request body (JSON)">
                        <el-input v-model="body" type="textarea" :rows="10" spellcheck="false" id="apib-body" />
                    </el-form-item>
                    <el-alert v-if="selected.multipart" type="warning" :closable="false" show-icon title="This endpoint takes a file upload. Use the application screens or a command line client for it." />
                    <el-form-item v-if="selected.method !== 'get'">
                        <el-checkbox v-model="confirmed" id="apib-confirm">I understand this request changes data on this server</el-checkbox>
                    </el-form-item>
                    <div class="apib-url">{{ builtUrl }}</div>
                    <el-button type="primary" id="apib-send" :loading="sending" :disabled="!canSend" @click="send">Send</el-button>
                    <el-button :disabled="!saveName" @click="saveRequest">Save request as</el-button>
                    <el-input v-model="saveName" size="small" placeholder="Name" style="width: 12rem; margin-left: 6px" />
                </el-form>
                <div v-if="snippetBase" class="apib-external" id="apib-external">
                    <h4>Use this request in an external system</h4>
                    <p class="apib-hint">
                        Scripts, integrations and other systems should call the API with an <strong>API token</strong>, not with your browser session.
                        Create one under <em>API tokens</em> in the user menu (administrators can also create tokens for a user in the Users tab), keep it secret,
                        and replace <code>{{ tokenPlaceholder }}</code> below. A token has the same access as its owner.
                    </p>
                    <el-radio-group v-model="snippetLang" size="small" id="apib-snippet-lang">
                        <el-radio-button v-for="l in languages" :key="l.id" :value="l.id">{{ l.label }}</el-radio-button>
                    </el-radio-group>
                    <el-button size="small" icon="CopyDocument" id="apib-snippet-copy" @click="copySnippet">Copy</el-button>
                    <pre class="apib-pre" id="apib-snippet">{{ snippet }}</pre>
                </div>
            </div>

            <div v-if="response" class="apib-response" id="apib-response">
                <h4>Response <span :class="statusClass">{{ response.status }} {{ response.statusText }}</span> <small>{{ response.ms }} ms</small></h4>
                <div v-if="response.contentType" class="apib-ct">{{ response.contentType }}</div>
                <pre class="apib-pre">{{ response.text }}</pre>
            </div>
            <el-alert v-if="sendError" type="error" show-icon :closable="false" :title="sendError" />

            <el-tabs v-model="tab" class="apib-tabs">
                <el-tab-pane label="History" name="history">
                    <el-button size="small" link @click="clearHistory" :disabled="history.length === 0">Clear history</el-button>
                    <div v-for="h in history" :key="h.id" class="apib-hist" @click="openHistory(h)">
                        <span class="apib-method" :class="h.method">{{ h.method.toUpperCase() }}</span> {{ h.url }}
                        <span class="apib-hs">{{ h.status }} &middot; {{ new Date(h.at).toLocaleString() }}</span>
                    </div>
                    <div v-if="history.length === 0" class="apib-hint">No requests yet. History is kept only in this browser for your account; bodies with passwords, tokens or other secrets are not stored.</div>
                </el-tab-pane>
                <el-tab-pane label="Saved requests" name="saved">
                    <div v-for="s in saved" :key="s.id" class="apib-hist">
                        <span @click="openSaved(s)"><strong>{{ s.name }}</strong> <span class="apib-method" :class="s.method">{{ s.method.toUpperCase() }}</span> {{ s.path }}</span>
                        <el-button size="small" link type="danger" @click="removeSaved(s.id)">Delete</el-button>
                    </div>
                    <div v-if="saved.length === 0" class="apib-hint">Nothing saved yet.</div>
                </el-tab-pane>
            </el-tabs>
        </div>
    </div>
</template>

<script lang="ts">
    import { buildRelativeUrl, mayKeepBody, buildSnippet, snippetLanguages, TOKEN_PLACEHOLDER, SnippetLanguage } from "../wiki/apiRules";
    import { defineComponent } from "vue";
    import axios from "axios";
    import { ElNotification } from "element-plus";
    import { getAccount } from "@/AccountState";

    interface Param { name: string; required: boolean; description: string; type: string; }
    interface Operation { id: string; method: string; path: string; tag: string; summary: string; pathParams: Param[]; queryParams: Param[]; hasBody: boolean; multipart: boolean; bodyExample: string; }
    interface HistoryEntry { id: string; at: number; method: string; url: string; path: string; status: number; pathValues: Record<string, string>; queryValues: Record<string, string>; body: string | null; }
    interface SavedRequest { id: string; name: string; method: string; path: string; pathValues: Record<string, string>; queryValues: Record<string, string>; body: string; }

    const methods = ["get", "post", "put", "patch", "delete"];
    const maxHistory = 50;

    function resolveRef(doc: any, ref: string): any {
        return ref.replace(/^#\//, "").split("/").reduce((node: any, part: string) => (node ? node[part] : undefined), doc);
    }

    function example(doc: any, schema: any, depth = 0): any {
        if (!schema || depth > 4) { return null; }
        if (schema.$ref) { return example(doc, resolveRef(doc, schema.$ref), depth + 1); }
        if (schema.allOf?.length) { return example(doc, schema.allOf[0], depth + 1); }
        if (schema.oneOf?.length) { return example(doc, schema.oneOf[0], depth + 1); }
        if (schema.enum?.length) { return schema.enum[0]; }
        switch (schema.type) {
            case "object": {
                const o: Record<string, any> = {};
                for (const [k, v] of Object.entries<any>(schema.properties ?? {})) { o[k] = example(doc, v, depth + 1); }
                return o;
            }
            case "array": return [example(doc, schema.items, depth + 1)];
            case "integer": case "number": return 0;
            case "boolean": return false;
            case "string": return schema.format === "date-time" ? new Date().toISOString() : schema.format === "uuid" ? "00000000-0000-0000-0000-000000000000" : "string";
            default: return schema.properties ? example(doc, { type: "object", properties: schema.properties }, depth) : null;
        }
    }

    /** Browser for the server's own OpenAPI description. Sends same-origin requests with the current session; keeps private history and saved requests in this browser. */
    export default defineComponent({
        name: "ApiBrowser",
        data() {
            return {
                loading: false, loadError: "", operations: [] as Operation[], filter: "", selected: null as Operation | null,
                pathValues: {} as Record<string, string>, queryValues: {} as Record<string, string>, body: "", confirmed: false,
                sending: false, sendError: "", response: null as null | { status: number; statusText: string; ms: number; text: string; contentType: string },
                tab: "history", history: [] as HistoryEntry[], saved: [] as SavedRequest[], saveName: "", userKey: "", snippetLang: "curl" as SnippetLanguage,
            };
        },
        computed: {
            groups(): { tag: string; operations: Operation[] }[] {
                const f = this.filter.trim().toLowerCase();
                const map = new Map<string, Operation[]>();
                for (const op of this.operations) {
                    if (f && !(op.path + " " + op.method + " " + op.summary + " " + op.tag).toLowerCase().includes(f)) { continue; }
                    if (!map.has(op.tag)) { map.set(op.tag, []); }
                    map.get(op.tag)!.push(op);
                }
                return [...map.entries()].sort((a, b) => a[0].localeCompare(b[0])).map(([tag, operations]) => ({ tag, operations }));
            },
            languages() { return snippetLanguages; },
            tokenPlaceholder(): string { return TOKEN_PLACEHOLDER; },
            /** Absolute URL of the current request on this server, or null while path parameters are missing. */
            snippetBase(): string | null {
                const rel = this.selected ? this.buildUrl(this.selected) : null;
                return rel ? new URL(rel, document.baseURI).href : null;
            },
            snippet(): string {
                if (!this.selected || !this.snippetBase) { return ""; }
                return buildSnippet(this.snippetLang, { method: this.selected.method, url: this.snippetBase, body: this.selected.hasBody ? this.body : "" });
            },
            builtUrl(): string {
                return this.selected ? this.buildUrl(this.selected) ?? "(fill in the path parameters)" : "";
            },
            canSend(): boolean {
                if (!this.selected || this.selected.multipart) { return false; }
                if (this.selected.method !== "get" && !this.confirmed) { return false; }
                return this.buildUrl(this.selected) !== null;
            },
            statusClass(): string {
                const s = this.response?.status ?? 0;
                return s >= 200 && s < 300 ? "apib-ok" : "apib-bad";
            },
        },
        async mounted() {
            const account = await getAccount();
            this.userKey = "fakesmtp.apibrowser." + (account.userName ?? "anonymous");
            this.history = this.read("history");
            this.saved = this.read("saved");
            await this.load();
        },
        methods: {
            async copySnippet() {
                try {
                    await navigator.clipboard.writeText(this.snippet);
                    ElNotification.success({ title: "Copied", message: "The token in the text is a placeholder: replace it with your API token." });
                } catch {
                    ElNotification.warning({ title: "Copy", message: "Copying is not allowed here; select the text and copy it." });
                }
            },
            /** Entries of earlier versions may hold bodies that are no longer kept: they are removed from the storage as well. */
            read(kind: "history" | "saved"): any[] {
                try {
                    const items: any[] = JSON.parse(localStorage.getItem(this.userKey + "." + kind) ?? "[]");
                    const unsafe = items.filter(i => !mayKeepBody(i.path, i.body));
                    unsafe.forEach(i => { i.body = kind === "history" ? null : ""; });
                    if (unsafe.length) { this.write(kind, items); }
                    return items;
                } catch { return []; }
            },
            write(kind: string, value: unknown) {
                localStorage.setItem(this.userKey + "." + kind, JSON.stringify(value));
            },
            async load() {
                this.loading = true;
                try {
                    const doc = (await axios.get("api/v1/swagger.json")).data;
                    const ops: Operation[] = [];
                    for (const [path, item] of Object.entries<any>(doc.paths ?? {})) {
                        for (const method of methods) {
                            const o = item[method];
                            if (!o) { continue; }
                            const params: any[] = [...(item.parameters ?? []), ...(o.parameters ?? [])].map(p => p.$ref ? resolveRef(doc, p.$ref) : p);
                            const content = o.requestBody?.content ?? {};
                            const json = content["application/json"] ?? content["application/*+json"];
                            const toParam = (p: any): Param => ({ name: p.name, required: !!p.required, description: p.description ?? "", type: p.schema?.type ?? "string" });
                            ops.push({
                                id: method + " " + path, method, path, tag: (o.tags?.[0] ?? "Other"), summary: o.summary ?? o.operationId ?? "",
                                pathParams: params.filter(p => p.in === "path").map(toParam), queryParams: params.filter(p => p.in === "query").map(toParam),
                                hasBody: !!o.requestBody, multipart: !!content["multipart/form-data"] && !json,
                                bodyExample: json ? JSON.stringify(example(doc, json.schema), null, 2) : "",
                            });
                        }
                    }
                    this.operations = ops;
                } catch {
                    this.loadError = "The API description could not be loaded (api/v1/swagger.json).";
                } finally {
                    this.loading = false;
                }
            },
            select(op: Operation) {
                this.selected = op;
                this.pathValues = {};
                this.queryValues = {};
                this.body = op.bodyExample;
                this.confirmed = false;
                this.response = null;
                this.sendError = "";
            },
            /** Builds a relative URL; refuses anything that could leave this server. */
            buildUrl(op: Operation, pathValues?: Record<string, string>, queryValues?: Record<string, string>): string | null {
                return buildRelativeUrl(op.path, op.pathParams, op.queryParams, pathValues ?? this.pathValues, queryValues ?? this.queryValues);
            },
            async send() {
                const op = this.selected;
                const url = op ? this.buildUrl(op) : null;
                if (!op || !url) { return; }
                this.sending = true;
                this.sendError = "";
                this.response = null;
                let data: unknown;
                if (op.hasBody && this.body.trim()) {
                    try { data = JSON.parse(this.body); } catch { this.sendError = "The request body is not valid JSON."; this.sending = false; return; }
                }
                const started = performance.now();
                try {
                    const r = await axios.request({ method: op.method as any, url, data, responseType: "arraybuffer", validateStatus: () => true, withCredentials: true });
                    const contentType = String(r.headers["content-type"] ?? "");
                    const bytes = r.data as ArrayBuffer;
                    let text: string;
                    if (/json|text|xml/i.test(contentType) || bytes.byteLength === 0) {
                        text = new TextDecoder().decode(bytes);
                        if (/json/i.test(contentType) && text) { try { text = JSON.stringify(JSON.parse(text), null, 2); } catch { /* keep as is */ } }
                        if (text.length > 200000) { text = text.substring(0, 200000) + "\n... (shortened)"; }
                    } else {
                        text = `(binary content, ${bytes.byteLength} bytes, not shown)`;
                    }
                    this.response = { status: r.status, statusText: r.statusText, ms: Math.round(performance.now() - started), text, contentType };
                    this.remember(op, url, r.status);
                } catch {
                    this.sendError = "The request could not be sent.";
                } finally {
                    this.sending = false;
                }
            },
            remember(op: Operation, url: string, status: number) {
                const keepBody = mayKeepBody(op.path, this.body);
                const entry: HistoryEntry = {
                    id: crypto.randomUUID(), at: Date.now(), method: op.method, url, path: op.path, status,
                    pathValues: { ...this.pathValues }, queryValues: { ...this.queryValues }, body: keepBody && op.hasBody ? this.body : null,
                };
                this.history = [entry, ...this.history].slice(0, maxHistory);
                this.write("history", this.history);
            },
            clearHistory() { this.history = []; this.write("history", this.history); },
            openHistory(h: HistoryEntry) {
                const op = this.operations.find(o => o.method === h.method && o.path === h.path);
                if (!op) { return; }
                this.select(op);
                this.pathValues = { ...h.pathValues };
                this.queryValues = { ...h.queryValues };
                if (h.body !== null) { this.body = h.body; }
            },
            saveRequest() {
                const op = this.selected;
                if (!op || !this.saveName) { return; }
                const keepBody = mayKeepBody(op.path, this.body);
                const item: SavedRequest = { id: crypto.randomUUID(), name: this.saveName, method: op.method, path: op.path, pathValues: { ...this.pathValues }, queryValues: { ...this.queryValues }, body: keepBody ? this.body : "" };
                this.saved = [item, ...this.saved];
                this.write("saved", this.saved);
                this.saveName = "";
            },
            openSaved(s: SavedRequest) {
                const op = this.operations.find(o => o.method === s.method && o.path === s.path);
                if (!op) { return; }
                this.select(op);
                this.pathValues = { ...s.pathValues };
                this.queryValues = { ...s.queryValues };
                if (s.body) { this.body = s.body; }
            },
            removeSaved(id: string) {
                this.saved = this.saved.filter(s => s.id !== id);
                this.write("saved", this.saved);
            },
        },
    });
</script>

<style scoped>
    .apib { display: flex; height: 100%; min-height: 0; flex: 1; }
    .apib-left { width: 340px; flex: 0 0 340px; border-right: 1px solid var(--el-border-color); display: flex; flex-direction: column; padding: 8px; }
    .apib-head { display: flex; align-items: center; gap: 8px; margin-bottom: 8px; }
    .apib-list { flex: 1; overflow: auto; margin-top: 8px; }
    .apib-tag { font-weight: 600; margin-top: 8px; }
    .apib-op { display: flex; gap: 6px; padding: 3px 4px; cursor: pointer; font-size: 0.85em; border-radius: 3px; }
    .apib-op:hover, .apib-op.active { background: var(--el-fill-color); }
    .apib-path { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .apib-method { display: inline-block; min-width: 3.6em; text-align: center; font-size: 0.75em; font-weight: 700; border-radius: 3px; padding: 1px 4px; color: #fff; background: #61affe; }
    .apib-method.post { background: #49cc90; } .apib-method.put { background: #fca130; } .apib-method.patch { background: #50e3c2; } .apib-method.delete { background: #f93e3e; }
    .apib-main { flex: 1; overflow: auto; padding: 12px 24px; }
    .apib-note, .apib-hint { margin-bottom: 10px; color: var(--el-text-color-secondary); }
    .apib-url { font-family: monospace; margin: 4px 0 10px; word-break: break-all; }
    .apib-pre { background: var(--el-fill-color-light); padding: 10px; overflow: auto; max-height: 420px; white-space: pre-wrap; }
    .apib-ok { color: var(--el-color-success); } .apib-bad { color: var(--el-color-danger); }
    .apib-hist { cursor: pointer; padding: 3px 0; font-size: 0.9em; display: flex; justify-content: space-between; }
    .apib-hs { color: var(--el-text-color-secondary); margin-left: 8px; }
    .apib-tabs { margin-top: 16px; }
</style>
