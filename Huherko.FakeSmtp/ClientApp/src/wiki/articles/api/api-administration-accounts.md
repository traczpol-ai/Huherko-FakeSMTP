---
title: API: accounts and access
summary: Endpoints for sign-in, tokens, passkeys, users, groups, access rules, export rights and Entra ID.
order: 60
admin: true
keywords: api, users, groups, access rules, tokens, passkeys, entra, użytkownicy, grupy, reguły dostępu
related: api-overview, users, access-rules, token-administration, entra-id
features: API.sweep.user_role, IDEM.create_user, AUTH.api_tokens, AUTH.passkeys, AUTH.entra
---
Access: **user** = every signed-in account, session or [token](wiki:api-authentication); **perm** = needs the named permission; **admin** = administrator, session or token; **session only** = only in the browser session of the panel, a token gets `403`.

## Account and sign-in

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/account/me` | anonymous | session state; also sets the `XSRF-TOKEN` cookie. Returns `isAuthenticated`, `userName`, `role`, `isAdministrator`, `mustChangePassword`, `canMarkMessagesRead`, `canDeleteMessages`, `setupRequired` |
| `POST /api/account/login` | anonymous | body `{ "userName", "password" }`; 200 with the same data as `me`, 401 with a generic error (wrong login, wrong password, locked), 401 when password sign-in is disabled for users |
| `POST /api/account/login/passkey` | anonymous | second step with a passkey: `{ "ticket", "credential" }`; the ticket comes from the answer of `login` |
| `POST /api/account/logout` | anonymous | ends the server-side session |
| `POST /api/account/change-password` | signed in, session only | body `{ "currentPassword", "newPassword", "confirmPassword" }`; also allowed while a password change is forced |
| `GET /api/account/entra/status` | anonymous | `{ "enabled", "localLoginEnabled", "tenants": [ { "id", "name" } ] }`: the enabled tenants (one sign-in button each) and the sign-in policy |
| `GET /api/account/entra/login?tenant={id}` | anonymous | starts the Entra sign-in for the tenant `id` from `status` (redirects to Microsoft); without `tenant` only while exactly one tenant is enabled |
| `GET /api/account/entra/callback` | anonymous | the redirect target registered in Azure (`code`, `state`, `error` query parameters); not called by hand |
| `GET /setup` | anonymous, only while no administrator exists | page for the first administrator |
| `POST /setup` | the same | creates the first administrator (form fields login, password, confirmation, token) |

## API tokens

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/account/tokens` | user, session only | your tokens: `id`, `name`, `display` (masked), `hint`, `createdAt`, `expiresAt`, last use, status |
| `POST /api/account/tokens` | user, session only | body `{ "name": "CI", "expiresInDays": 90 }` (name up to 128 characters, days 1 to 365). Returns `{ "token": {...}, "value": "fakesmtp_..." }`; **the value is shown only here** |
| `DELETE /api/account/tokens/{tokenId}` | user, session only | revoke |
| `GET /api/admin/users/{userId}/tokens` | admin, session only | tokens of a user |
| `DELETE /api/admin/users/{userId}/tokens/{tokenId}` | admin, session only | revoke a user's token |
| `GET /api/account/tokens/settings` | user, session only | limits for the create form: `tokenLength`, `defaultExpiryDays`, `maxExpiryDays` |
| `GET /api/admin/api-tokens` | admin, session only | tokens of all accounts: owner (`userId`, `userName`), name, `hint` (first 3 and last 3 characters, never the value), dates, status |
| `DELETE /api/admin/users/{userId}/tokens` | admin, session only | reset: revoke all active tokens of the account, returns `{ "revoked": n }` |
| `GET /api/admin/api-tokens/settings` | admin, session only | limits for new tokens |
| `PUT /api/admin/api-tokens/settings` | admin, session only | body `{ "tokenLength": 64, "defaultExpiryDays": 90, "maxExpiryDays": 365 }`; length 64 to 128, lifetime at most 365 days; affects new tokens only |

Limits: 20 active tokens per account; a token cannot be created with a token.

## Passkeys

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/account/passkeys` | user, session only | your passkeys and whether one is required |
| `POST /api/account/passkeys/options` | user, session only | starts a registration, gives the options for the browser |
| `POST /api/account/passkeys` | user, session only | completes it: `{ "name", "credential" }` |
| `DELETE /api/account/passkeys/{id}` | user, session only | removes a passkey |
| `GET /api/admin/passkeys/settings` | admin, session only | requirement for all, number of users without a passkey |
| `PUT /api/admin/passkeys/settings` | admin, session only | `{ "requireForAllLocalUsers": true }`; ends the sessions of local users |
| `DELETE /api/admin/users/{id}/passkeys` | admin, session only | removes all passkeys of an account |

## Users, groups and access rules

All of these are for administrators in a browser session only.

All of these are **admin, session only**.

| Request | Purpose |
| --- | --- |
| `GET /api/admin/users` | accounts |
| `GET /api/admin/users/{id}` | accounts |
| `POST /api/admin/users` | body `{ "userName", "displayName", "role": "User" or "Administrator", "authMethod": "Local" or "Entra", "password", "confirmPassword", "entraUpn", "entraTenantId", "canMarkMessagesRead", "canDeleteMessages", "canViewAllRecipients", "defaultMailbox" }`; for `Entra` no password is given, `entraUpn` defaults to the login and `entraTenantId` (a configured Tenant ID) may be left out while one tenant exists; 201 |
| `PUT /api/admin/users/{id}` | partial update: `userName`, `displayName`, `role`, `isEnabled`, `mustChangePassword`, `defaultMailbox` (empty = Default) and the three permissions |
| `POST /api/admin/users/{id}/reset-password` | `{ "newPassword", "confirmPassword" }` (user must change it at next sign in) |
| `POST /api/admin/users/{id}/unlock` | clears a lock-out |
| `GET /api/admin/legacy-users` | entries of the old `ServerOptions.Users` list that are not accounts yet; import creates them as User accounts (passwords hashed, `defaultMailbox` kept) |
| `POST /api/admin/legacy-users/import` | entries of the old `ServerOptions.Users` list that are not accounts yet; import creates them as User accounts (passwords hashed, `defaultMailbox` kept) |
| `DELETE /api/admin/users/{id}` | deletes (not yourself, not the last administrator) |
| `GET /api/admin/user-groups` | groups (numeric ids) |
| `GET /api/admin/user-groups/{id}` | groups (numeric ids) |
| `POST /api/admin/user-groups` | body `{ "name", "description", "isEnabled", "canMarkMessagesRead", "canDeleteMessages", "canViewAllRecipients", "memberIds": [guid] }` |
| `PUT /api/admin/user-groups/{id}` | body `{ "name", "description", "isEnabled", "canMarkMessagesRead", "canDeleteMessages", "canViewAllRecipients", "memberIds": [guid] }` |
| `DELETE /api/admin/user-groups/{id}` | delete a group |
| `GET /api/admin/user-groups/{id}/access-rules` | rules of a group (same body as for users) |
| `PUT /api/admin/user-groups/{id}/access-rules` | rules of a group (same body as for users) |
| `GET /api/admin/user-groups/{id}/access-rules/expression` | the same as text: `{ "expression", "expectedVersion" }` |
| `PUT /api/admin/user-groups/{id}/access-rules/expression` | the same as text: `{ "expression", "expectedVersion" }` |
| `GET /api/admin/access-rule-types` | the list of rule type names |
| `GET /api/admin/users/{id}/access-rules` | rules, `version`, whether they apply |
| `PUT /api/admin/users/{id}/access-rules` | replace: `{ "expectedVersion", "rules": [ { "type", "value", "isEnabled" } ], "groups": [ { "operator": "AND" or "OR", "rules": [...], "groups": [...] } ] }`; 409 on a stale version |
| `GET /api/admin/users/{id}/access-rules/expression` | the same as text `{ "expression", "expectedVersion" }` |
| `PUT /api/admin/users/{id}/access-rules/expression` | the same as text `{ "expression", "expectedVersion" }` |
| `GET /api/admin/users/{id}/access-rules/preview` | what the user sees now (count, unread, mailboxes, 10 newest) |
| `POST /api/admin/users/{id}/access-rules/preview` | the same for proposed rules in the body, without saving |
| `POST /api/admin/access-expressions/test` | `{ "expression", "samples": [ { "envelopeFrom", "headerFrom", "recipients", "clientAddress", "localAddress", "localPort" } ] }` returns `valid`, `errors` (with positions), `normalized`, `matches` per sample |
| `GET /api/admin/acl-objects` | object groups |
| `GET /api/admin/acl-objects/{id}` | object groups |
| `POST /api/admin/acl-objects` | `{ "name", "description", "kind", "entries": [...] }` (kind: addresses, domains or IPs) |
| `PUT /api/admin/acl-objects/{id}` | `{ "name", "description", "kind", "entries": [...] }` (kind: addresses, domains or IPs) |
| `DELETE /api/admin/acl-objects/{id}` | refused while rules use the group |
| `GET /api/admin/export-permissions` | users, groups and the list of all permissions |
| `PUT /api/admin/export-permissions/users/{id}` | `{ "permissions": ["EXPORT_CSV", "EXPORT_PDF"] }` (EML, MSG, CSV, XLSX, PDF, PST, OTHER_USERS) |
| `PUT /api/admin/export-permissions/groups/{id}` | `{ "permissions": ["EXPORT_CSV", "EXPORT_PDF"] }` (EML, MSG, CSV, XLSX, PDF, PST, OTHER_USERS) |

Example, make a user see mail sent to them:

```json
{ "expression": "RECIPIENT_EMAIL = \"alice@example.com\" OR SENDER_DOMAIN = partners.example", "expectedVersion": "<version from GET>" }
```

## Entra ID

| Request | Access | Purpose |
| --- | --- | --- |
| `GET /api/admin/entra/settings` | admin, session only | shared settings: `{ "localLoginEnabled" }` (password sign-in for users) |
| `PUT /api/admin/entra/settings` | admin, session only | shared settings: `{ "localLoginEnabled" }` (password sign-in for users) |
| `GET /api/admin/entra/tenants` | admin, session only | the configured Entra ID tenants (with `clientSecretConfigured` and `linkedAccounts`) |
| `POST /api/admin/entra/tenants` | admin, session only | `{ "name", "tenantId", "clientId", "scopes", "redirectUri", "isEnabled" }` |
| `PUT /api/admin/entra/tenants/{id}` | admin, session only | `{ "name", "tenantId", "clientId", "scopes", "redirectUri", "isEnabled" }` |
| `DELETE /api/admin/entra/tenants/{id}` | admin, session only | deletes a tenant (refused while accounts are linked to it) |
| `POST /api/admin/entra/tenants/{id}/test` | admin, session only | tests discovery of the tenant's metadata |
| `GET /api/admin/entra/setup` | admin, session only | `{ "codeSignInAvailable", "redirectUri" }`: what the automatic setup needs |
| `POST /api/admin/entra/setup` | admin, session only | `{ "name", "redirectUri" }`; starts the automatic setup and returns `{ "id", "userCode", "verificationUri", "expiresIn", "interval" }` |
| `POST /api/admin/entra/setup/{id}/progress` | admin, session only | asks for the progress every `interval` seconds; after the sign-in at Microsoft it creates the application and returns `{ "completed", "tenant", "consentUrl" }` |
| `DELETE /api/admin/entra/setup/{id}` | admin, session only | cancels a running setup |
| `GET /api/admin/entra/links` | admin, session only | links of accounts |
| `PUT /api/admin/entra/links/{userId}` | admin, session only | `{ "tenantId", "expectedUpn", "objectId" }` (`tenantId` may be left out while one tenant exists; UPN or object ID at least) |
| `DELETE /api/admin/entra/links/{userId}` | admin, session only | unlink |
