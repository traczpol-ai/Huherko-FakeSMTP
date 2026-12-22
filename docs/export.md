# Exporting messages

Signed-in users can export messages from the message list: **Export** button in the toolbar, or **Export...** in the right-click menu. A wizard guides you through Format, Scope, Fields, Options, Summary and Export. Exports run in the background; the last step shows progress, lets you cancel and offers the download.

## Formats

| Format | Result | Notes |
| --- | --- | --- |
| EML | ZIP, one `.eml` per message | Folders become directories. |
| MSG | ZIP, one `.msg` per message | Verified by reading back, not in Outlook. |
| CSV | One file, a row per message | UTF-8, optional BOM, comma or semicolon, optional header, formula protection. |
| XLSX | One workbook | Optional sheet per folder, sheets split at the row limit. |
| PDF | One combined PDF, or a ZIP with one PDF per message | See "PDF details" below. |
| PST | Outlook data file (Unicode PST) with the folder structure, or a ZIP of several PST files | See "PST details" below. |

## PDF details

Options (`options` of the request, case-insensitive): `pdfMode` (`combined` or `zip`), `orientation` (`portrait` or `landscape`), `headers` (From, To, Cc, Bcc, date; default true), `messageId`, `folder`, `exportDate`, `pageNumbers` (default true), `titlePage` and `toc` (combined mode only; the table of contents links to the messages and every message is also a bookmark), `attachments` (`list`, `embed` or `none`). PST: `pstMaxSizeMb`.

- The PDF is written by the server itself (no third-party PDF library). Text uses an embedded subset of the DejaVu Sans font (Bitstream Vera licence, see `Server/Export/Fonts`), so Polish and other Latin, Greek and Cyrillic text is shown and can be searched and copied. Characters the font does not have (emoji, CJK) appear as `?`.
- Only visible text is used. HTML bodies are reduced to plain text: scripts, styles, images, links and forms are dropped, nothing is fetched from the network and the PDF contains no scripts, links to the outside, or forms. Formatting and inline images are not reproduced.
- Attachments are listed with their sizes; with `embed` each attachment (up to 10 MB each and 50 MB per PDF) is stored inside the PDF and can be opened from the reader's attachments pane.
- A combined PDF is limited to 2000 messages and a message text is cut at 300,000 characters; use one PDF per message for larger exports.
- Verified by structure checks and an independent text extraction in the automated tests, and by opening a sample produced by the same font code in poppler (`pdftotext`, `pdftoppm`). Not verified in Adobe Reader or a browser's PDF viewer.

## PST details

The PST is written by the server itself (no PST library exists for .NET with a suitable licence) following the public [MS-PST] specification: node database, lists/tables/properties layer and messaging layer. Folders are kept (user folder paths), with the usual "Deleted Items". Each message carries subject, sender, To/Cc/Bcc, dates, text and HTML body, transport headers, Message-ID, read and flagged state, attachments (files, nested messages as .eml, inline images with Content-ID). Option `pstMaxSizeMb` (50 to 40000, default 2000) splits a large export into several files delivered as a ZIP.

- Verified: every automated build writes sample PST files and reads them back with libpff (an independent reader) comparing folders, subjects, bodies, recipients and attachment bytes (also 1200 messages in one folder and a 9 MB attachment); a structural check in the tests covers the header, CRCs, page and block signatures and the node and block indexes.
- **Not verified: opening the files in Microsoft Outlook.** Outlook is not available here, so compatibility with Outlook is unconfirmed. If Outlook reports a damaged file, the Inbox Repair tool or importing the EML/MSG export are the fallbacks; please report it.
- Not included: categories (they need named properties), RTF bodies, search folders, the name-to-id map is minimal, at most 300 attachments per message, attachments over 200 MB are skipped (reported in the job messages), no password or encryption.

## Scope

Selected messages, a folder (optionally with subfolders), search results, or everything you may see. A date range can be added. Only messages in your own scope are exported; permissions are re-checked while the job runs.

## Permissions

`EXPORT_EML`, `EXPORT_MSG`, `EXPORT_CSV`, `EXPORT_XLSX`, `EXPORT_PDF` and `EXPORT_PST` are set per user and per group under **Export access** (administrator tab). Existing accounts keep EML and MSG. Exporting another user's mailbox needs `EXPORT_OTHER_USERS`, even for administrators.

## Templates

Format, columns and options can be saved as a personal template; administrators can also save global templates.

## API

`POST /api/exports`, `GET /api/exports`, `GET /api/exports/{id}`, `GET /api/exports/{id}/download`, `DELETE /api/exports/{id}`, `GET /api/exports/options`, `/api/exports/templates`. See the OpenAPI document of the running server.

## Configuration

`ExportRetentionHours` (default 24), `ExportMaxMessages` (default 100000 per job), `ExportMaxConcurrentJobs` (default 2). A user can have at most 20 unfinished jobs. Folder names that would be a path (`..`, `C:`) are changed in archives. Files are stored in the `exports` folder of the data directory and removed after the retention time.

## Limitations

Relay server and relay policy are not stored with messages, so they are not export columns. `GET /api/messages/{id}/download` is not gated by `EXPORT_EML`. The UI has not been exercised in a browser by automated tests.
