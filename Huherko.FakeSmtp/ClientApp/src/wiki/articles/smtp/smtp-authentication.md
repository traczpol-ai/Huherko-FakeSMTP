---
title: SMTP authentication
summary: Accept any login, require a real account, or check OAuth2 tokens.
order: 30
admin: true
keywords: auth, plain, login, cram-md5, xoauth2, oauth2, credentials, uwierzytelnianie, logowanie smtp, dane logowania
related: smtp-server, mail-tls, users, api-tokens, smtp-expressions
features: SMTP.auth
where: Settings, SMTP Server and General
access: Administrator
requires: accounts for a strict check
status: partly-verified
statusNote: OAuth2 tokens of an identity provider are tested with a simulated provider only.
---
By default a program may send without signing in, and if it signs in, any user name and password are accepted. This is convenient for tests: the application keeps its normal configuration.

## Step by step

### Require a real account

1. Create an account in [Users](wiki:users). The person or the program has to change a temporary password in the panel first.
2. Open Settings, **General** and switch on **Require Authentication (SMTP, IMAP, POP3)**.
3. Open **SMTP Server** and switch off **Allow Any Credentials**.
4. Press **Save** and test with a wrong password: the server answers `535`.

Both switches are needed. With step 2 alone the client has to sign in, but any password is accepted.

## Options and defaults

| Option | Default | Setting |
| --- | --- | --- |
| Require authentication | off | `ServerOptions:AuthenticationRequired` |
| Allow any credentials | on | `ServerOptions:SmtpAllowAnyCredentials` |
| Methods without TLS | PLAIN, LOGIN, CRAM-MD5, XOAUTH2 | `ServerOptions:SmtpEnabledAuthTypesWhenNotSecureConnection` |
| Methods with TLS | the same | `ServerOptions:SmtpEnabledAuthTypesWhenSecureConnection` |
| OAuth2 authority, audience, issuer | empty | `ServerOptions:OAuth2Authority`, `ServerOptions:OAuth2Audience`, `ServerOptions:OAuth2Issuer` |
| Credentials expression | empty | `ServerOptions:CredentialsValidationExpression`, see [Expressions](wiki:smtp-expressions) |

## How credentials are checked

1. If there is a credentials expression, it alone decides.
2. If **Allow Any Credentials** is on, everything is accepted.
3. A token `fakesmtp_...` over XOAUTH2 is checked as an [API token](wiki:api-tokens) of the account.
4. Another XOAUTH2 token is checked with the OAuth2 authority. Its subject has to be the same as the user name, and the account has to exist.
5. PLAIN and LOGIN are checked with the password of the account. Five failures lock it for 5 minutes.

CRAM-MD5 does not work with accounts, because the server stores only a hash of the password.

## Example

Only encrypted connections may use a password:

```json
{
  "ServerOptions": {
    "TlsMode": "StartTls",
    "AuthenticationRequired": true,
    "SmtpAllowAnyCredentials": false,
    "SmtpEnabledAuthTypesWhenNotSecureConnection": "",
    "SmtpEnabledAuthTypesWhenSecureConnection": "PLAIN,LOGIN,XOAUTH2"
  }
}
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| `530 Authentication is required` | configure user name and password in the application |
| `535` although the password is right | the account is locked, disabled, has a temporary password, or needs a [passkey](wiki:passkey-policy): use an API token with XOAUTH2 |
| The client offers no sign-in | no method is allowed for connections without TLS; use TLS or allow one |
| OAuth2 fails | read the [server log](wiki:server-log): it names the reason, for example "subject mismatch" |

## Limitations

The former list `Users` in the settings file still works for logins that are not accounts. It is **deprecated**, because the passwords are readable. **Access**, Users shows a button to import it, see [Users](wiki:users#import-old-smtp-users).

## Security

PLAIN and LOGIN send the password in readable form unless the connection is encrypted. An account that signs in over SMTP decides only about the [default mailbox](wiki:mailbox-routing); it does not limit the sender address.
