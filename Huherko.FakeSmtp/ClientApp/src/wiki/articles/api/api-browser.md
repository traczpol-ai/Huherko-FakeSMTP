---
title: API browser
summary: Try API calls in the panel and copy ready examples for curl, PowerShell, Python, JavaScript and C#.
order: 30
keywords: api browser, try, test, snippet, curl, powershell, python, c#, przeglądarka api, przykłady kodu
related: api-overview, api-authentication, api-tokens
features: UI.api_browser_wiki
where: API browser in the header
access: every account; it lists only operations that you may use
requires: nothing
status: verified
---
![API browser](wiki/apibrowser.png)

## Step by step

1. Open **API browser** and search for an operation, for example `counts`.
2. Fill in the parameters and, if necessary, the body.
3. For everything except GET tick the confirmation, because the call changes real data.
4. Press **Send**. Below you see code, time and answer.
5. Copy an example for your language. Replace `fakesmtp_YOUR_API_TOKEN` with a [token](wiki:api-tokens).

## Options and defaults

| Element | Meaning |
| --- | --- |
| Search | method, address or description |
| History | the last 50 requests in this browser, for each account |
| Saved requests | requests that you gave a name |
| Examples | curl, PowerShell, Python (requests), JavaScript (fetch), C# (HttpClient) |

## Example

Find `GET /api/messages`, type `invoice` for `searchTerms` and press **Send**. The curl example below contains the same parameter.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| An operation is missing | your role cannot use it |
| The answer is `400` | the body is not correct; the answer names the field |
| A file has to be uploaded | not possible here: use `curl -F` |

## Limitations

- It sends requests only to this server.
- Upload of files is not possible.
- Examples for calls that need a browser session do not work with a token, see [API authentication](wiki:api-authentication#what-a-token-cannot-do).

## Security

The calls run with your session and really change data. History and saved requests stay in this browser. Bodies with passwords, tokens or other secrets, and all answers, are not stored.
