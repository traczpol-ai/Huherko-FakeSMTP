# Microsoft Entra ID sign-in

Entra ID is used **only to authenticate**. Accounts are never created automatically and Entra groups or roles grant nothing: the role, local user groups and access rules always come from the local account.

## Setup (administrator)

1. In the Azure portal register an application (single tenant). Add a **Web** redirect URI: `https://<server>/api/account/entra/callback`. If you do not create a client secret, enable "Allow public client flows" instead; the flow always uses PKCE.
2. Optional client secret: set the environment variable `Entra__ClientSecret` (or `Entra:ClientSecret` in configuration). It is never stored in the database, shown in the UI or written to logs.
3. Open the **Entra ID** tab, enter Tenant ID (directory GUID), Client ID, scopes (`openid profile email`) and the redirect URI (recommended to set explicitly), then **Test discovery** and **Save**.
4. Link accounts (see below). Only then can people use **Sign in with Microsoft** on the login page.

## Linking accounts

Linking is explicit. For each local user the administrator enters the Entra UPN/e-mail, the object ID, or both.
- With a UPN only, the entry is *pending*: the first successful sign-in whose `preferred_username`/`upn`/`email` matches binds the entry to the user's immutable Entra object ID (`oid`).
- From then on only the pair (tenant, object ID) identifies the person; a changed or reused e-mail address has no effect, and a different Entra object with the same address cannot take over the account.
- One Entra object can be linked to one local account only. A sign-in with no link, a wrong tenant, or a disabled local account is refused and audited (`auth.entra.login_denied`).

## Password sign-in policy

"Password sign-in" can be turned off for ordinary users once Entra sign-in is enabled. Administrators can always sign in locally (emergency access), so a broken Entra configuration cannot lock everybody out. IMAP/POP3 keep using local passwords; Entra users who need those protocols need a local password set by an administrator.

## Security notes

Authorization code flow with PKCE (S256), `state` and `nonce` in a signed 10-minute HttpOnly cookie; the id_token signature, issuer, audience, lifetime, nonce and tenant (`tid`) are validated against the tenant's OpenID Connect metadata. Only `common`/`organizations` tenants are refused. Audit events: `auth.login.succeeded` (`method=entra`), `auth.entra.login_denied`, `auth.entra.settings_updated`, `auth.entra.link_set`, `auth.entra.link_removed`.
