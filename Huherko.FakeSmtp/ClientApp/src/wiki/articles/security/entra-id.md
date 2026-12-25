---
title: Microsoft Entra ID
summary: Sign in with Microsoft accounts of one or several tenants.
order: 80
admin: true
keywords: entra, azure ad, sso, oidc, microsoft, tenant, logowanie microsoft, logowanie jednokrotne
related: users, sign-in, other-settings, passkey-policy
features: AUTH.entra, AUTH.entra_live_signin, UI.entra_form, UI.entra_setup
where: Settings, Entra ID
access: Administrator
requires: an application in Microsoft Entra ID, and HTTPS for the panel
status: partly-verified
statusNote: Tested with a simulated identity provider. The automatic setup and a sign-in against a real Microsoft tenant were not tested by the project.
---
Entra ID only proves who somebody is. Role, groups and access rules always come from the account in Huherko FakeSMTP, and unknown people never get an account automatically.

![Entra ID](wiki/entra-settings.png)

## Step by step

### Automatic setup

1. Open the panel under its `https` address, then Settings, **Entra ID**, **Integrate with Entra ID**.
2. Check the description of the application and the redirect URI, and press **Connect**.
3. Press **Copy the code and open Microsoft**, paste the code, sign in as Global Administrator or Cloud Application Administrator and approve *Register new applications*. Microsoft shows the name *Microsoft Graph Command Line Tools*, its own tool through which the application is created. The program never sees your password.
4. Press **Approve at Microsoft**, so that nobody is asked at the first sign-in.
5. Go on with step 3, **Connect people**.

If your organisation blocks the sign-in with a code or this tool, use the command in the same window: run it in Azure Cloud Shell and paste the last line that it prints. Steps 1 and 2 below are only for a setup by hand.

### 1. Register the application at Microsoft

1. Open the Entra admin center, **App registrations**, **New registration**.
2. Choose accounts of this organisation only (single tenant).
3. Add the redirect URI `https://mail-test.example/api/account/entra/callback`. The type **Mobile and desktop applications** works without a secret, the type **Web** needs one.
4. Create a client secret, but only for the type **Web**.
5. Note the tenant ID and the client ID.

### 2. Add the tenant

1. Only with a secret: put it into the environment of the service:

```bash
Entra__Tenants__0__TenantId=11111111-1111-1111-1111-111111111111
Entra__Tenants__0__ClientSecret=REPLACE_WITH_THE_SECRET
```

2. Restart the service.
3. Open Settings, **Entra ID** and press **Add tenant manually**. Fill in name, tenant ID, client ID and redirect URI and tick **Enabled**.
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
| Microsoft reports AADSTS7000218 | the redirect URI has the type **Web** and no secret is set: set one, or use the type **Mobile and desktop applications** |
| Microsoft reports AADSTS700025 | the application works without a secret, but the server still has one: remove it |
| "Test discovery" fails | the tenant ID is wrong, or the server cannot reach `login.microsoftonline.com` |
| The sign-in is refused | no account is linked, it belongs to another tenant or it is disabled; the [audit log](wiki:audit-log) shows `auth.entra.login_denied` with the reason |
| A tenant cannot be deleted | accounts are still linked: press **Unlink** first |

## Limitations

- Groups and roles of Entra ID are ignored.
- The tenants `common` and `organizations` are refused.
- Without internet nobody can sign in with Microsoft; keep a local administrator.

## Security

The program uses the code flow with PKCE and checks signature, issuer, audience, lifetime, nonce and tenant. The secret is never stored in the database, shown or logged. Every change is recorded as `auth.entra.*`.
