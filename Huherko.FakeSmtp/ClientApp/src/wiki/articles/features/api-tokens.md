---
title: API tokens
summary: Create and revoke tokens for scripts, build pipelines and mail programs.
order: 40
keywords: token, bearer, automation, ci, revoke, tokeny, automatyzacja, klucz api
related: api-authentication, token-administration, api-browser, mail-clients
features: AUTH.api_tokens, UI.api_tokens_form, IDEM.token_revoke
where: user menu, API tokens
access: every signed-in account
requires: a browser session; a token cannot create tokens
status: verified
---
A token lets a program call the REST API in your name without your password.

## Step by step

1. Open the user menu and choose **API tokens**.
2. Type a name, for example "CI pipeline", and the lifetime in days.
3. Press **Create token**.
4. Copy the value at once. It is shown only this one time.
5. Store it like a password, for example in the secret store of your build system.

To end a token press **Revoke** in the list. It stops working with the next request.

## Options and defaults

| Property | Value |
| --- | --- |
| Name | up to 128 characters |
| Lifetime | 1 day up to the maximum of the administrator, at most 365 days; 90 by default |
| Length | 64 characters, up to 128 if the administrator sets more |
| Number | 20 active tokens for each account |

The list shows the name, the first and last three characters, the status, the expiry date and the last use.

## Example

```bash
export TOKEN="fakesmtp_YOUR_API_TOKEN"
curl -H "Authorization: Bearer $TOKEN" "http://127.0.0.1:5000/api/messages?pageSize=5"
```

The expected answer is `200` with a JSON list. More examples are in the [API browser](wiki:api-browser).

## Problems and fixes

| Problem | Fix |
| --- | --- |
| `401` | the token is wrong, expired or revoked, or the account is disabled |
| `403` | the role or a permission is missing, or the endpoint accepts only a browser session |
| "At most 20 active tokens per user" | revoke one that you do not need |
| "Token lifetime must be between 1 and ... days" | choose a shorter one |
| The value is lost | create a new token and revoke the old one |

## Limitations

- A token has all rights of its owner; it cannot be limited to a part of them.
- It cannot manage accounts, access rules, relay rules or tokens and cannot change the password.
- There are no tokens without an expiry date.

## Security

Use an account of its own with few rights for automation. The server stores only a hash of the token. A change of the password does not end tokens; disabling or deleting the account does. Events: `api_token.created`, `api_token.revoked`, `api_token.denied`.
