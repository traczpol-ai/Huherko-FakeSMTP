# Exporting messages

Signed-in users can export messages from the message list: **Export** button in the toolbar, or **Export...** in the right-click menu. A wizard guides you through Format, Scope, Fields, Options, Summary and Export. Exports run in the background; the last step shows progress, lets you cancel and offers the download.

## Formats

| Format | Result | Notes |
| --- | --- | --- |
| EML | ZIP, one `.eml` per message | Folders become directories. |
| MSG | ZIP, one `.msg` per message | Verified by reading back, not in Outlook. |
| CSV | One file, a row per message | UTF-8, optional BOM, comma or semicolon, optional header, formula protection. |
| XLSX | One workbook | Optional sheet per folder, sheets split at the row limit. |
| PDF, PST | Not implemented yet | Rejected by the API. |

## Scope

Selected messages, a folder (optionally with subfolders), search results, or everything you may see. A date range can be added. Only messages in your own scope are exported; permissions are re-checked while the job runs.

## Permissions

`EXPORT_EML`, `EXPORT_MSG`, `EXPORT_CSV`, `EXPORT_XLSX` (and the reserved `EXPORT_PDF`, `EXPORT_PST`) are set per user and per group under **Export access** (administrator tab). Existing accounts keep EML and MSG. Exporting another user's mailbox needs `EXPORT_OTHER_USERS`, even for administrators.

## Templates

Format, columns and options can be saved as a personal template; administrators can also save global templates.

## API

`POST /api/exports`, `GET /api/exports`, `GET /api/exports/{id}`, `GET /api/exports/{id}/download`, `DELETE /api/exports/{id}`, `GET /api/exports/options`, `/api/exports/templates`. See the OpenAPI document of the running server.

## Configuration

`ExportRetentionHours` (default 24), `ExportMaxMessages` (default 100000 per job), `ExportMaxConcurrentJobs` (default 2). Files are stored in the `exports` folder of the data directory and removed after the retention time.

## Limitations

Relay server and relay policy are not stored with messages, so they are not export columns. `GET /api/messages/{id}/download` is not gated by `EXPORT_EML`. The UI has not been exercised in a browser by automated tests.
