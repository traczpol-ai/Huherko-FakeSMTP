# API sending, import, multi-select and dark mode

Features taken as ideas from the smtp4dev project (issues #2156, #2158 and PRs #2103, #2104, #2114), written from scratch
for the Huherko FakeSMTP permission model (ADR-049). None of them widens the scope of access: every request goes
through the user's ACL rules and the administrator's relay rules.

## Reply: the To field uses the Reply-To header

For **Reply** the To field gets the address from the `Reply-To` header, or the sender when there is none. **Reply All** adds the recipients
from the To header. Previously (a bug inherited from smtp4dev, issue #2158) the To field got the content of the first other
header, usually `Received` with a date.

## Selecting many messages

The message list has a column of checkboxes when the user can delete messages or is an administrator.

- **Delete (N)** deletes all selected messages after confirmation. It needs the "Can delete messages" permission,
  which an administrator grants (the same as for a single message). Only messages within the user's ACL scope are deleted;
  other people's are skipped as if they did not exist.
- **Relay (N)...** (administrator only) forwards the selected messages. An empty address field = the original recipients
  of each message. Each message goes through the [relay rules](relay.md) separately; the panel shows how many left
  and how many were blocked or failed.
- With nothing selected the buttons work as before, on the open message. The selection covers the current page of the list.

API (for scripts, also with a token):

| Method | Path | Permission | Body | Response |
|---|---|---|---|---|
| `POST` | `/api/messages/bulk/delete` | "Can delete messages" | `{ "ids": ["...", "..."] }` | `{ "deleted": [...], "notFound": [...] }` |
| `POST` | `/api/messages/bulk/relay` | Administrator | `{ "ids": [...], "overrideRecipientAddresses": ["a@x"] }` | `{ "results": [{ "id", "status", "detail" }] }` |

`status` is `relayed`, `blocked` (relay rules or relay off), `failed` (SMTP server error) or `notFound`.
One request covers at most 500 messages (more, or an empty list = `400`). Every deletion and every relay
is audited separately.

## Dark mode: preview colours

In dark mode the message preview (HTML without its own dark-mode support, and text) has its colours inverted by default,
so that it does not glare white. This changes how a message looks (for example a red logo becomes turquoise).
The **Invert colours** switch on the preview bar (visible only in dark mode) turns the inversion off; the setting
is remembered in the browser. The same is in Settings → User Settings → "Invert message preview colours in
dark mode". The default for new browsers is set by `ClientOptions:InvertPreviewInDarkMode`
(`true`) in `appsettings.json`. The filter acts on the preview element, so HTML isolation (sandbox and CSP) does not change.

## Custom headers when sending (`POST /api/messages/send`)

A regular send (administrator only, also with an administrator API token) accepts custom headers through the `header`
URL parameter, repeated for each header, in the form `Name: value`:

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: text/html" \
  --data '<p>Body</p>' \
  "http://127.0.0.1:5000/api/messages/send?from=qa@my-company.test&to=dev@customer.test&subject=Test&deliverToAll=false&header=X-Test-Run%3A%2042&header=Reply-To%3A%20support%40my-company.test"
```

Headers that describe the sender, the recipients, the transport trail or the MIME structure cannot be given: `From`, `Sender`,
`To`, `Cc`, `Bcc`, `Resent-*`, `Return-Path`, `Delivered-To`, `X-Original-To`, `Subject`, `Message-ID`, `Date`,
`MIME-Version`, `Content-*`, `Received`, `Received-SPF`, `Authentication-Results`, `ARC-*`, `DKIM-Signature`.
Such a header, a name with disallowed characters, a value with a line break (an attempt at header injection)
or longer than 998 characters, and more than 50 headers give `400` with a description on the `header` field. This way the relay rules see
the same sender that ends up in the message.

## Sending a ready-made message (`POST /api/messages/send/raw`)

A whole `.eml` file (`Content-Type: message/rfc822`, at most 50 MB) leaves without any change to its content. Administrator only
(session or administrator API token).

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: message/rfc822" \
  --data-binary @message.eml "http://127.0.0.1:5000/api/messages/send/raw"
```

- `from` (optional): the envelope sender (MAIL FROM). Defaults to the `Sender` header, then the first `From` address.
- `to` (optional): the envelope recipients (RCPT TO), comma-separated. Defaults to everyone in `To`, `Cc` and `Bcc`.
- The `Bcc` header is not sent. A missing `Message-ID` is filled in by the server.

The gates are the same as for Compose ([relay.md](relay.md)): relay consent, at least one rule, and a
`FORWARD` rule with scope `MANUAL` or `BOTH` for every envelope recipient. In addition **every sender separately**
(envelope, `From`, `Sender`) must pass the rules, so a message with `From: ceo@bank.test` cannot be sent by
giving an allowed address in the envelope. `Received` headers from the file are not taken into account (the `RELAY_HOST`
and `RELAY_IP` conditions apply only to received mail). Responses: `200`, `400` (bad file, no sender or recipients,
bad address), `403` (not an administrator), `409` (relay off or blocked by rules). Every attempt is
in the audit log (`message.relayed`, `kind` = `raw`).

## Importing `.eml` and `.msg` into a chosen folder

The **Import** button imports files into the mailbox and folder selected in the list (for example **Sent**). In the API:
`PUT /api/messages?mailboxName=Default&folderName=Sent` with a `message/rfc822` body (administrator only). An Outlook `.msg` file is accepted the same way
(`Content-Type: application/vnd.ms-outlook`; detected by its signature). Users import `.eml`/`.msg` files into their own folders with
`POST /api/messages/import` (multipart, `files` plus `folder`, e.g. `Sent` or `Projects/Alpha`).

- The mailbox and folder must exist (`INBOX` case-insensitively). Otherwise `400`; a mailbox with no folders is no longer created,
  as used to happen with a typo in the name.
- Without `folderName` the message goes to `INBOX`. A message in `Sent` is marked as read immediately.
- The import is in the audit log (`message.imported` with the mailbox and folder).
- Users decide who sees an imported message, also later: `GET/POST /api/messages/{id}/shares` and `DELETE /api/messages/{id}/shares/{grantId}`
  (owner and administrators; `404` for everyone else and for mail received over SMTP). `POST` takes `{"userIds": [...], "groupIds": [...]}`.
  Revoking is immediate on every channel. `Bcc` headers are removed from imported messages. Audit: `message.shared`, `message.share_revoked`.
- An imported message is subject to the ACL like any other. The envelope of an `.eml` file is untrusted, so
  `RECIPIENT_EMAIL`, `ENVELOPE_SENDER` and IP rules do not cover it; a user will see it through a `HEADER_FROM`
  or `SENDER_DOMAIN` rule (see [roles-and-acl.md](roles-and-acl.md)).
