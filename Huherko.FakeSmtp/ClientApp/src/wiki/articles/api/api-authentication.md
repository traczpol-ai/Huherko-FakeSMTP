---
title: API authentication
summary: API tokens, browser sessions, and what a token cannot do.
order: 20
keywords: bearer, token, cookie, csrf, xsrf, 401, 403, uwierzytelnianie, autoryzacja, sesja
related: api-tokens, api-overview, panel-protection, token-administration
features: AUTH.api_tokens, API.sweep.anonymous, API.sweep.user_role
---
## Scripts use a token

```bash
curl -H "Authorization: Bearer $TOKEN" http://127.0.0.1:5000/api/messages/counts
```

A token has the role, permissions and access rules of its owner. Create it in the user menu, see [API tokens](wiki:api-tokens).

Good practice: one account for each script, with the role User and only the necessary access rules.

## Without sign-in

Only these are open: `/api/health`, `/api/branding`, the sign-in endpoints, and `/setup` until the first administrator exists.

## What a token cannot do

These areas accept only the browser session of the panel and answer `403` to a token:

- accounts, user groups, access rules, object groups, export permissions
- relay rules, Entra ID, branding, passkey settings
- API tokens and the change of a password

A token of an administrator **can** change server settings, listeners and the TLS certificate and can read the logs. Protect it like a password.

## Browser session

The panel uses the cookie `fakesmtp.auth`. It is valid for 8 hours after the last use.

- By default the API accepts this cookie only from the panel itself. A script with a copied cookie gets `401` (`ServerOptions:RequireApiTokenForExternalClients`).
- Requests that change something also need the header `X-XSRF-TOKEN` with the value of the cookie `XSRF-TOKEN`. Without it the answer is `400`. A token does not need this header.

## Mail protocols

A token also works as the OAuth2 access token (`XOAUTH2`) for SMTP, IMAP and POP3, see [Set up a mail program](wiki:mail-clients#example).

## Limits

By default 1200 requests in a minute for each account and 600 for each address without sign-in, see [Panel protection](wiki:panel-protection).
