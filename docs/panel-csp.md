# Content-Security-Policy of the panel

The panel (single-page app, Wiki, API Browser) sends a Content-Security-Policy that the browser **enforces** by default. Setting `ServerOptions:ContentSecurityPolicyMode`:

| Value | Header | Effect |
|---|---|---|
| `Enforce` (default) | `Content-Security-Policy` | blocks what the policy does not allow; violations are logged |
| `ReportOnly` | `Content-Security-Policy-Report-Only` | blocks nothing; violations are logged |
| `Off` | none | |

Unknown or empty values behave like `Enforce`. Message content (HTML bodies, attachments) is served with its own enforcing, sandboxed policy; the panel policy is not added to it.

## Policy

`default-src 'self'; script-src 'self' blob:; worker-src 'self' blob:; style-src 'self'; img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self'; frame-src 'self' data: blob:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'; report-to csp`

It allows only the panel's own resources: scripts, style files, images and fonts from the same origin, blob workers (editor, compatibility check), images from `data:` and `blob:` and the same-origin SignalR connection. No inline scripts or styles, no `unsafe-eval` and no other hosts. Styles that Vue and Element Plus set from code (`element.style`) are not inline styles for the browser and need no exception; a `<style>` element or a `style` attribute in HTML is blocked, so put styles in a CSS file. The same goes for HTML that is parsed in the panel (`innerHTML`, `DOMParser`): the reply editor gets the styles of quoted and pasted text through `utils/editorStyles.ts`.

## The message preview

A frame that is filled from code (`srcdoc`) inherits the policy of the page that holds it. The message therefore sits in a page of its own, `preview-frame.html`, which has its own policy (`PreviewFramePolicy`) and holds the sandboxed frame with the message:

| Address | Used for | Policy |
|---|---|---|
| `preview-frame.html` | a sanitised message | no scripts, nothing remote |
| `preview-frame.html?remote=1` | the original message, when an administrator switches the sanitiser off for it | no scripts; remote images, styles and fonts are allowed |

This policy is always enforced, also when `ContentSecurityPolicyMode` is `ReportOnly` or `Off`.

## Reports

The browser sends violations to `/csp-report` through the Reporting API (header `Reporting-Endpoints`, HTTPS and localhost only). The script `csp-report.js`, the first one on the page, sends them as well, so they also arrive over plain HTTP and from browsers without the Reporting API; a violation that arrives twice is logged once. The endpoint is anonymous ( because the login page is covered too) and stores nothing in the database: each distinct violation
(directive, blocked URI, source file) becomes one log line `CSP violation: directive=... blocked=... source=... document=...`,
at most 200 distinct ones per run of the server, query strings removed, control characters replaced, body limited to 16 KB.
Read them in **Server log** or the log file. Every distinct violation is also appended to `csp-reports.log` next to the settings file (capped at 1 MB, then rotated to `csp-reports.log.1`). An administrator downloads it from the web UI with the **Download CSP reports** button in the **Server log** tab, or `GET api/admin/csp-reports`; `DELETE api/admin/csp-reports` clears it.

## Going back to report-only

If something added to the panel is blocked (a custom script, a remote image or font in a branding customisation, a reverse proxy that injects a script), the browser console shows `Refused to ...` and the server log shows `CSP violation` lines. Set `ContentSecurityPolicyMode` to `ReportOnly` (restart the service) to stop blocking while you fix it, then back to `Enforce`. `Off` sends no header.

## Tests

`tools/qa/tests/test_ui_csp.py` runs in the QA workflow (Chromium, Firefox, WebKit). It checks that the header is the blocking one and that `ReportOnly` and `Off` switch it, and it fails on any `securitypolicyviolation` event or CSP console message while visiting every panel route, the Wiki pages, the API Browser, a message with an HTML body in every tab, the themes, Settings, the export wizard, sign-in and sign-out. The xUnit tests in `PanelContentSecurityPolicyTests` cover the mode to header mapping.
