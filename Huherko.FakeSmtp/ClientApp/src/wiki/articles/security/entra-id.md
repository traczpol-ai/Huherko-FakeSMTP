---
title: Microsoft Entra ID
summary: Sign in with Microsoft accounts of one or several tenants.
order: 80
admin: true
keywords: entra, azure ad, sso, oidc, microsoft, tenant, logowanie microsoft, logowanie jednokrotne
related: users, sign-in, other-settings, passkey-policy
features: AUTH.entra, AUTH.entra_live_signin, UI.entra_form
where: Settings, Entra ID
access: Administrator
requires: an application in Microsoft Entra ID, and HTTPS for the panel
status: partly-verified
statusNote: Tested with a simulated identity provider. A sign-in against a real Microsoft tenant was not tested by the project.
---
Entra ID only proves who somebody is. Role, groups and access rules always come from the account in Huherko FakeSMTP, and unknown people never get an account automatically.

![Entra ID](wiki/entra-settings.png)

## Step by step

### 1. Register the application at Microsoft

1. Open the Entra admin center, **App registrations**, **New registration**.
2. Choose accounts of this organisation only (single tenant).
3. Add a redirect URI of the type **Web**: `https://mail-test.example/api/account/entra/callback`.
4. Create a client secret, or allow public client flows if you want to work without one.
5. Note the tenant ID and the client ID.

### 2. Add the tenant

1. Put the secret into the environment of the service:

```bash
Entra__Tenants__0__TenantId=11111111-1111-1111-1111-111111111111
Entra__Tenants__0__ClientSecret=REPLACE_WITH_THE_SECRET
```

2. Restart the service.
3. Open Settings, **Entra ID** and press **Add tenant**. Fill in name, tenant ID, client ID and redirect URI and tick **Enabled**.
4. Press **Test discovery**, then **Save**.

### 3. Connect people

- New person: [Users](wiki:users), **New user**, **Microsoft Entra ID**. Type the e-mail address or UPN.
- Existing account: Settings, **Entra ID**, choose the user and the tenant, type UPN or object ID and press **Link account**.

At the first sign-in the account is bound to the permanent object ID of the person. After that a changed e-mail address makes no difference.

## Options and defaults

| Field | Meaning | Default |
| --- | --- | --- |
| Name | text of the button "Sign in with ..." | |
| Tenant ID, Client ID | from the registration | |
| Scopes | requested information | `openid profile email` |
| Redirect URI | has to be the same as at Microsoft | |
| Enabled | shows the button on the login page | off |
| Password sign-in | off = local users cannot use passwords, also not over IMAP, POP3 and SMTP; administrators still can | on |

## Example

Two companies use the same server: add both tenants. The login page shows two buttons, and each account belongs to one tenant.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Microsoft reports a wrong redirect URI | copy the address exactly, with `https://` and without a slash at the end |
| "Test discovery" fails | the tenant ID is wrong, or the server cannot reach `login.microsoftonline.com` |
| The sign-in is refused | no account is linked, it belongs to another tenant or it is disabled; the [audit log](wiki:audit-log) shows `auth.entra.login_denied` with the reason |
| A tenant cannot be deleted | accounts are still linked: press **Unlink** first |

## Limitations

- Groups and roles of Entra ID are ignored.
- The tenants `common` and `organizations` are refused.
- Without internet nobody can sign in with Microsoft; keep a local administrator.

## Security

The program uses the code flow with PKCE and checks signature, issuer, audience, lifetime, nonce and tenant. The secret is never stored in the database, shown or logged. Every change is recorded as `auth.entra.*`.
