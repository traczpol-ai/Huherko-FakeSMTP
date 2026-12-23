---
title: How a message is processed
summary: From the connection to the stored message; what the sender can rely on.
order: 20
keywords: processing, queue, encoding, mime, envelope, przetwarzanie, kolejka, koperta, kodowanie
related: how-it-works, mailbox-routing, sessions, smtp-expressions, read-messages
features: SMTP.html_and_alternative, SMTP.multiple_recipients, SMTP.envelope_bcc, SMTP.unicode, SMTP.long_subject, SMTP.attachments, SMTP.large_message, SMTP.aborted_connections, SMTP.eml_roundtrip, SMTP.durability_ack, RESILIENCE.task_queue, RECOVERY.smtp_interrupted_transfer, PROP.smtp_roundtrip, DIFF.mime_parser, DIFF.mime_parser_nested, RFC5321.verbs_case, RFC5321.sequence, RFC5321.syntax_errors, RFC5321.rset_noop_quit, RFC5321.vrfy, RFC5321.null_sender, RFC5321.dot_stuffing, RFC5321.end_of_data, RFC5321.line_length, RFC5321.command_line_length, RFC5321.no_data_loss_on_pipelining, RFC5321.quit_without_message, RFC2047.encoded_words, RFC2231.filename, RFC2045.transfer_encodings, RFC5322.address_syntax, IDEM.smtp_at_least_once, TEST.integrity
---
## The conversation

1. The client connects. Over the limit it gets `421`.
2. `EHLO` or `HELO`. If the client starts TLS, it has to greet again.
3. `AUTH`, if the client signs in.
4. `MAIL FROM` with the **envelope sender**. An empty sender (`<>`) is allowed.
5. `RCPT TO` for each **envelope recipient**. The [recipient expression](wiki:smtp-expressions) can refuse one.
6. `DATA` and the content. Only a dot on its own line ends it.
7. The message expression can refuse the message.
8. The message is stored. After that the client gets `250 Mail accepted`.

If the connection breaks before step 8, nothing is stored. If it breaks after the answer `250`, the message is safe, even if the computer fails.

## Envelope and header

An SMTP message has two sets of addresses. The panel shows both.

| | Envelope | Header |
| --- | --- | --- |
| Comes from | `MAIL FROM`, `RCPT TO` | `From`, `To`, `Cc` lines in the content |
| Decides about | mailbox, access rules for recipients | what a mail program shows |
| Hidden recipients (BCC) | yes | normally not |

A person without the permission "Can see all recipients" sees from the envelope only the addresses that are also in the header, and the own ones. See [Users](wiki:users#permissions).

## Storage

- The content is stored byte by byte as it was received. **Source** and **Download** give the same bytes.
- Subject, sender, text and attachments are decoded for the list, the search and the view: base64, quoted-printable, encoded words and Unicode, including Polish letters.
- A message with a broken structure is stored too. The view then shows "Message parse error".
- Each recipient belongs to one [mailbox](wiki:mailbox-routing). A message for three recipients of the same mailbox is stored once.
- A client that sends the same message twice gets two messages. The server does not look for duplicates.

## After the storage

Retention by number, the mail rules of the users and the automatic relay run in the background. A slow relay server does not hold up the next message.

## Order and speed

Messages are written one after another by one queue. Many connections at the same time are possible; they share this queue.
