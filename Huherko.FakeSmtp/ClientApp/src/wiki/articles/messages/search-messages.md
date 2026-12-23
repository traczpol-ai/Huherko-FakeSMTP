---
title: Search and filter messages
summary: Search box and field filters, for example by date, sender, IP address or listener.
order: 40
keywords: search, filter, find, date, wyszukiwanie, filtry, szukanie, data, nadawca
related: message-list, export-messages, api-messages
features: UI.search, UI.filters_panel
where: tab Messages, Search and Filters
access: everybody, for the messages of the own access rules
requires: nothing
status: verified
---
## Step by step

1. Choose the mailbox and the folder in which you want to search.
2. Type a word into **Search**. The list changes while you type.
3. For more precise criteria press **Filters** and fill in one or more fields.
4. **Clear filters** and the x in the search box end the search.

## Options and defaults

**Search** looks for the text in subject, sender, recipients, body and names of attachments. Upper and lower case make no difference.

| Filter | Meaning | Example |
| --- | --- | --- |
| From, To, Cc, Subject | contains the text | `invoice` |
| Message-ID | exact value | `<abc@example.com>` |
| Received | from and to | today 08:00 to 12:00 |
| Source IP | address or network of the sending computer | `10.0.0.0/8` |
| SMTP listener | port, or address and port, of the arrival | `2525`, `10.0.0.5:2525` |
| Attachments | with or without | |
| MAIL FROM, RCPT TO | addresses of the envelope | `app@example.com` |

All fields and the search box have to match (AND). The number on the button counts the filters.

## Example

All messages of the server 10.0.0.12 to the domain example.com since yesterday: Source IP `10.0.0.12`, RCPT TO `@example.com`, and the date.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| A field shows an error | the value is wrong, for example an IP address; nothing is searched until it is correct |
| Nothing is found | the search covers only the chosen folder; look in the others, too |
| Imported messages are missing with Source IP | an imported file has no sending computer |

## Limitations

There are no wildcards, no OR and no saved searches. A script can use the same filters in the [API](wiki:api-messages#list-and-search).

## Security

Hidden recipients are not found by people who may not see them.
