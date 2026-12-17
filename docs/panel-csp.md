# Content-Security-Policy of the panel

The panel (single-page app, Wiki, API Browser) sends a Content-Security-Policy. It starts in **report-only** mode: nothing is blocked, the
browser only reports what the policy would block. Setting `ServerOptions:ContentSecurityPolicyMode`:

| Value | Header | Effect |
|---|---|---|
| `ReportOnly` (default) | `Content-Security-Policy-Report-Only` | blocks nothing; violations are logged |
| `Enforce` | `Content-Security-Policy` | blocks what the policy does not allow |
| `Off` | none | |

Unknown values behave like `ReportOnly`. Message content (HTML bodies, attachments) is served with its own enforcing, sandboxed policy; the panel policy is not added to it.

## Policy

`default-src 'self'; script-src 'self' blob:; worker-src 'self' blob:; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self'; frame-src 'self' data: blob:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'; report-uri /csp-report`

It follows the panel's own resources: scripts and styles from the same origin, blob workers (editor, compatibility check), inline styles (the UI library), images from `data:` and `blob:`, the same-origin SignalR connection and the sandboxed preview frame. No `unsafe-eval`, no remote origins.

## Reports

The browser posts violations to `/csp-report` (anonymous, because the login page is covered too). The endpoint stores nothing: each distinct violation
(directive, blocked URI, source file) becomes one log line `CSP report-only violation: directive=... blocked=... source=... document=...`,
at most 200 distinct ones per run of the server, query strings removed, control characters replaced, body limited to 16 KB.
Read them in **Server log** or the log file. Every distinct violation is also appended to `csp-reports.log` next to the settings file (capped at 1 MB, then rotated to `csp-reports.log.1`). An administrator downloads it from the web UI with the **Download CSP reports** button in the **Server log** tab, or `GET api/admin/csp-reports`; `DELETE api/admin/csp-reports` clears it.

## Moving to Enforce

1. Use the panel normally on HTTPS: log in, open messages, Wiki, API Browser, Settings, the editors, Export.
2. Look for `CSP report-only violation` lines. Expected first: `script-src-elem ... inline` for the colour-scheme script in `index.html`; move it into a file (or allow it by hash) before enforcing.
3. When a full session leaves no lines, set `ContentSecurityPolicyMode` to `Enforce` and check the panel again; `Off` or `ReportOnly` undo it.
