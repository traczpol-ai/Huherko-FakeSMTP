# Content-Security-Policy of the panel

The panel (single-page app, Wiki, API Browser) sends a Content-Security-Policy that the browser **enforces** by default. Setting `ServerOptions:ContentSecurityPolicyMode`:

| Value | Header | Effect |
|---|---|---|
| `Enforce` (default) | `Content-Security-Policy` | blocks what the policy does not allow; violations are logged |
| `ReportOnly` | `Content-Security-Policy-Report-Only` | blocks nothing; violations are logged |
| `Off` | none | |

Unknown or empty values behave like `Enforce`. Message content (HTML bodies, attachments) is served with its own enforcing, sandboxed policy; the panel policy is not added to it.

## Policy

`default-src 'self'; script-src 'self' blob:; worker-src 'self' blob:; style-src 'self' 'unsafe-inline' https: http:; img-src 'self' data: blob: https: http:; font-src 'self' data: https: http:; connect-src 'self'; frame-src 'self' data: blob:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'; report-uri /csp-report`

It follows the panel's own resources: scripts and styles from the same origin, blob workers (editor, compatibility check), inline styles (the UI library), images from `data:` and `blob:`, the same-origin SignalR connection and the sandboxed preview frame. No `unsafe-eval`, no remote scripts, frames or connections. Remote images, styles and fonts are allowed because the message preview frame inherits the panel policy and an administrator can switch the HTML sanitiser off for one message to see the original; the frame adds its own policy (sanitised: nothing remote, unsanitised: no scripts, frames or forms), so a remote image appears only after that explicit step.

## Reports

The browser posts violations to `/csp-report` (anonymous, because the login page is covered too). The endpoint stores nothing: each distinct violation
(directive, blocked URI, source file) becomes one log line `CSP violation: directive=... blocked=... source=... document=...`,
at most 200 distinct ones per run of the server, query strings removed, control characters replaced, body limited to 16 KB.
Read them in **Server log** or the log file. Every distinct violation is also appended to `csp-reports.log` next to the settings file (capped at 1 MB, then rotated to `csp-reports.log.1`). An administrator downloads it from the web UI with the **Download CSP reports** button in the **Server log** tab, or `GET api/admin/csp-reports`; `DELETE api/admin/csp-reports` clears it.

## Going back to report-only

If something added to the panel is blocked (a custom script, a remote image or font in a branding customisation, a reverse proxy that injects a script), the browser console shows `Refused to ...` and the server log shows `CSP violation` lines. Set `ContentSecurityPolicyMode` to `ReportOnly` (restart the service) to stop blocking while you fix it, then back to `Enforce`. `Off` sends no header.

## Tests

`tools/qa/tests/test_ui_csp.py` runs in the QA workflow (Chromium, Firefox, WebKit). It checks that the header is the blocking one and that `ReportOnly` and `Off` switch it, and it fails on any `securitypolicyviolation` event or CSP console message while visiting every panel route, the Wiki pages, the API Browser, a message with an HTML body in every tab, the themes, Settings, the export wizard, sign-in and sign-out. The xUnit tests in `PanelContentSecurityPolicyTests` cover the mode to header mapping.
