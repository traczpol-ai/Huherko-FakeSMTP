# Microsoft Entra ID sign-in

Entra ID is used **only to authenticate**. Accounts are never created automatically and Entra groups or roles grant nothing: the role, local user groups and access rules always come from the local account.

## Setup (administrator)

You can integrate **several Entra ID tenants** (for example one per company or customer). Every tenant is a separate configuration with its own **Sign in with Microsoft** button on the login page; every account belongs to exactly one tenant.

### Automatic

Open the **Entra ID** tab and press **Integrate with Entra ID**. The program creates its application in your tenant and adds the tenant here: single tenant, the redirect URI of this server, the delegated permissions `openid`, `profile` and `email`, no client secret (PKCE).

- **Sign-in with a code.** The panel shows what will be created. Press **Connect**, copy the code, paste it at Microsoft, sign in as Global Administrator, Cloud Application Administrator or Application Administrator and approve *Register new applications* (`AppRegistration.Create`). Nothing has to be registered before: the sign-in goes through *Microsoft Graph Command Line Tools*, the application of Microsoft that Graph PowerShell uses, so Microsoft shows this name. The program never sees a password; the token is used for one request and is never stored or logged. The server needs access to `login.microsoftonline.com` and `graph.microsoft.com`. Afterwards you can remove the approval at Microsoft: **Enterprise applications**, *Microsoft Graph Command Line Tools*, **Permissions**. To use an own multi-tenant application instead (public client flows, delegated permission `AppRegistration.Create`), set its client ID as `Entra:SetupClientId`.
- **Command.** Microsoft recommends that organisations block the sign-in with a code. The dialog then offers a Bash command for Azure Cloud Shell (needs an Azure subscription) or for the Azure CLI; paste the last line that it prints. The program gets no access to Entra ID.

Both ways need the panel address as `https` (`http` only for localhost). Afterwards press **Approve at Microsoft** to approve the application for the whole organisation, then link the accounts. Remove a client secret that is still configured for the same tenant (or the old `Entra__ClientSecret`): Microsoft refuses secrets from an application of this type.

### By hand

1. In each Azure tenant register an application (single tenant) and add the redirect URI `https://<server>/api/account/entra/callback` (the same address for all tenants). Its type decides about the secret: **Mobile and desktop applications** works without one (PKCE), **Web** needs a client secret, otherwise Microsoft answers with AADSTS7000218.
2. Client secret per tenant, only for the type **Web**: it is never stored in the database, shown in the UI or written to logs. Put it in the server configuration, matched to the tenant by its Tenant ID:
   ```
   Entra__Tenants__0__TenantId=11111111-1111-1111-1111-111111111111
   Entra__Tenants__0__ClientSecret=...
   Entra__Tenants__1__TenantId=33333333-3333-3333-3333-333333333333
   Entra__Tenants__1__ClientSecret=...
   ```
   (`Entra:Tenants:N:TenantId` and `Entra:Tenants:N:ClientSecret` in configuration files; N is any index, only the Tenant ID matters.) The former single `Entra__ClientSecret` still works and applies to the oldest tenant only.
3. Open the **Entra ID** tab and press **Add tenant manually**: name (shown on the button), Tenant ID (directory GUID), Client ID, scopes (`openid profile email`), redirect URI (if you leave it empty for a new tenant, the address you are using for the panel is saved when it is `https` or `localhost`; check that it is the registered one; the page shows a message while a tenant has none) and **Enabled**. **Test discovery** checks the tenant's metadata. A tenant can be edited, disabled (its button disappears, links are kept) or deleted. A tenant with linked accounts cannot be deleted and its Tenant ID cannot be changed; unlink the accounts first. The Tenant ID is unique and the last enabled tenant cannot be disabled or deleted while password sign-in for users is off.
4. Link accounts (see below). Only then can people use **Sign in with Microsoft** on the login page.

### Upgrading from a single tenant

The upgrade migration copies the former single configuration into the tenant list as the tenant **Default** (same Tenant ID, Client ID, scopes, redirect URI and enabled state), so sign-ins and links keep working with no action. You can rename it. `Entra__ClientSecret` keeps working for it. The old `PUT api/admin/entra/settings` with tenant fields no longer exists: the settings now only hold the password sign-in policy, and tenants are managed under `api/admin/entra/tenants`.

## Creating Entra accounts (automatic mapping by e-mail)

In **Users > New user** choose **Microsoft Entra ID** as authentication. No password is set (the account cannot sign in with a password) and the account is marked as pending: its e-mail/UPN (the login if it is an e-mail address, otherwise the optional e-mail field) is stored as the expected UPN. The first successful Microsoft sign-in whose `preferred_username` (or `upn`) matches it binds the account to the person's object ID; afterwards only (tenant, object ID) counts. Choose the account's **tenant** in the form (it can be left out while exactly one tenant is configured). The e-mail is matched only inside that tenant, one e-mail can wait on one account only per tenant, and an e-mail address alone never links a **local** account or creates a new one.

## Linking accounts

For accounts that already exist, linking is explicit. For each local user the administrator chooses the tenant and enters the Entra UPN/e-mail, the object ID, or both (a user has one link, so one tenant).
- With a UPN only, the entry is *pending*: the first successful sign-in whose `preferred_username` (or `upn`) matches binds the entry to the user's immutable Entra object ID (`oid`).
- From then on only the pair (tenant, object ID) identifies the person (the same object ID in another tenant is a different identity); a changed or reused e-mail address has no effect, and a different Entra object with the same address cannot take over the account.
- One Entra object can be linked to one local account only. A sign-in with no link, a wrong tenant, or a disabled local account is refused and audited (`auth.entra.login_denied`).

## Password sign-in policy

"Password sign-in" can be turned off for ordinary users once at least one tenant is enabled. Administrators can always sign in locally (emergency access), so a broken Entra configuration cannot lock everybody out. The same policy applies to IMAP, POP3 and SMTP AUTH: while password sign-in is off, ordinary users cannot use their password there either (audit reason `local_login_disabled`); mail clients sign in with OAuth2 (XOAUTH2) using an API token of the account (see [passkeys](passkeys.md)). Administrators keep password access.

## Security notes

Authorization code flow with PKCE (S256), `state` and `nonce` in a signed 10-minute HttpOnly cookie; the id_token signature, issuer, audience, lifetime, nonce and tenant (`tid`) are validated against the tenant's OpenID Connect metadata. Only `common`/`organizations` tenants are refused. Audit events: `auth.login.succeeded` (`method=entra`), `auth.entra.login_denied`, `auth.entra.settings_updated`, `auth.entra.tenant_created`, `auth.entra.tenant_updated`, `auth.entra.tenant_deleted`, `auth.entra.app_registered`, `auth.entra.link_set`, `auth.entra.link_removed`.

## Not verified

The automatic setup and the sign-in against real Entra tenants, in particular with two tenants at once, are not verified: the flow is covered by automated tests with a simulated identity provider and by the UI checked against mocked answers.
