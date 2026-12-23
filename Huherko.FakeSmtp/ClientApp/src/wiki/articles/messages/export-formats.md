---
title: Export formats
summary: EML, MSG, CSV, XLSX, PDF and PST with all options and limits.
order: 120
keywords: eml, msg, csv, xlsx, pdf, pst, outlook, excel, columns, formaty, kolumny
related: export-messages, export-permissions
features: EXPORT.csv, EXPORT.xlsx, EXPORT.eml, EXPORT.msg, EXPORT.pdf, EXPORT.pst, EXPORT.outlook_open
status: partly-verified
statusNote: All files are read back by independent programs in the automated tests. Opening PST and MSG files in Microsoft Outlook was not tested.
---
## Which format

| Format | Use it for | Result |
| --- | --- | --- |
| EML | other mail programs, exact copies | ZIP with one file for each message |
| MSG | Outlook | ZIP with one file for each message |
| CSV | evaluation with scripts | one file, one line for each message |
| XLSX | Excel | one workbook |
| PDF | reading and printing | one document, or a ZIP with one for each message |
| PST | Outlook data file with folders | one file, or a ZIP with several |

## Options

| Format | Option | Values | Default |
| --- | --- | --- | --- |
| CSV | separator | comma, semicolon | comma |
| CSV | BOM for Excel | on, off | on |
| CSV, XLSX | column headers | on, off | on |
| XLSX | separate sheet for each folder | on, off | off |
| PDF | documents | combined, one for each message | combined |
| PDF | orientation | portrait, landscape | portrait |
| PDF | header, Message-ID, folder, export date, page numbers | on, off | header and page numbers on |
| PDF | title page, table of contents | on, off | off; only in a combined document |
| PDF | attachments | list, embed, leave out | list |
| PST | largest file | 50 to 40000 MB | 2000 MB |

## Columns of CSV and XLSX

Message ID, Message-ID header, From, From e-mail, To, To e-mails, Cc, Bcc, Subject, Sent, Received, Size, Folder, Read, Flagged, Categories, number, names, sizes and types of the attachments, sender IP, sender domain, recipient domains, Relayed, Relayed to, Relay date, Relay error, text body, HTML body.

Cells that begin with `=`, `+`, `-` or `@` get a prefix, so that a spreadsheet does not run them as a formula.

## Limits

| Format | Limit |
| --- | --- |
| PDF | 2000 messages in a combined document; text of one message up to 300,000 characters; attachments up to 10 MB each and 50 MB in a document |
| PDF | HTML is reduced to text without images and links; characters outside Latin, Greek and Cyrillic, such as emoji, appear as `?` |
| PST | 300 attachments for each message; attachments over 200 MB are skipped; no categories |
| all | Bcc only with the permission to see all recipients |

## If Outlook does not open a PST file

Try the Inbox Repair tool of Outlook, or export as EML or MSG. Please report the problem.
