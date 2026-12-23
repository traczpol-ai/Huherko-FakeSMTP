---
title: Panel protection
summary: Content security policy, rate limits, request forgery protection and headers.
order: 110
admin: true
keywords: csp, hsts, rate limit, csrf, antiforgery, headers, 429, nagłówki bezpieczeństwa, limit żądań
related: panel-https, api-authentication, server-settings, security-model
features: SEC.csp, SEC.csrf_mitigation, SEC.headers_cors_methods, SEC.rate_limits, SEC.rate_limit_memory, SEC.server_injection, SEC.websocket, UI.csp_enforced, ADMIN.csp_reports, API.security_headers, HTML.sanitizer
where: active automatically; reports in Monitoring, Server Log
access: Administrator for the settings and reports
requires: nothing
status: verified
---
These mechanisms are active after the installation. Normally you change nothing.

## Step by step

### Look at blocked content

1. Open Monitoring, **Server Log** and search for "CSP violation".
2. Press **Download CSP reports** for the collected file.

### Something of your own is blocked

A proxy that adds a script to the pages is a usual reason. Set `ContentSecurityPolicyMode` to `ReportOnly`, restart, repair the cause and set it back to `Enforce`.

## Options and defaults

| Protection | Default | Setting |
| --- | --- | --- |
| Content Security Policy: only scripts of the program run | `Enforce` | `ServerOptions:ContentSecurityPolicyMode` |
| Requests of one account | 1200 in a minute | `ServerOptions:ApiRateLimitPerMinute` |
| Requests of one address without sign-in | 600 in a minute | `ServerOptions:ApiAnonymousRateLimitPerMinute` |
| Strict-Transport-Security | 180 days, only with HTTPS | `ServerOptions:HstsMaxAgeSeconds` |
| Cookie sessions only for the panel | on | `ServerOptions:RequireApiTokenForExternalClients` |
| Cleaning of message HTML | on | `ServerOptions:DisableMessageSanitisation` |

Always active: protection against request forgery for every change, session cookies that scripts cannot read, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, `Permissions-Policy`, no storing of messages in the browser cache, a sandbox for the message preview.

## Example

A load test needs more requests:

```json
{
  "ServerOptions": {
    "ApiRateLimitPerMinute": 12000
  }
}
```

## Problems and fixes

| Answer | Fix |
| --- | --- |
| `429` with `Retry-After` | wait this number of seconds, or raise the limit |
| `401` for a script with a cookie | use an [API token](wiki:api-tokens) |
| `400` after a long time without a sign-in | reload the page and repeat |

## Limitations

Behind a proxy all people without a sign-in can share one address and so one limit.

## Security

Do not switch these mechanisms off on a server that others can reach. `Off` and `DisableMessageSanitisation` make it possible that a received message attacks the browser of an administrator.
