# Export release report (ADR-064)

## 1. Formats
EML and MSG (ZIP, folders kept), CSV, XLSX, PDF (combined or ZIP of one PDF per message) and PST (Unicode, split into several files when large). See [export.md](export.md).

## 2. Modified files
`Controllers/MessageTransferController.cs` (EML/MSG permission guard), `Data/FakeSmtpDbContext.cs`, `DbModel/AppUser.cs`, `DbModel/UserGroup.cs`, `Server/Audit/AuditEntry.cs`, `Server/Settings/ServerOptions.cs`, `Startup.cs`, `Huherko.FakeSmtp.csproj`, `ClientApp` (`messagelist.vue`, `home.vue`), `.github/workflows/fork-windows-package.yml` (libpff verification step), docs.

## 3. New files
`DbModel/ExportJob.cs`, `Data/ExportModelConfiguration.cs`, migration `AddExportJobs`, `Server/Export/*` (model, permissions, columns, tabular writers, row builder, runner, job service, background service, file store, PDF and PST exports), `Server/Export/Pdf/*`, `Server/Export/Pst/*`, `Server/Export/Fonts/*`, `Controllers/ExportsController.cs`, `Controllers/AdminExportPermissionsController.cs`, UI `ExportsController.ts`, `exportwizard.vue`, `exportpermissions.vue`, `tools/verify-pst.py`, tests `ExportTests`, `ExportPdfTests`, `ExportPstTests`.

## 4. Libraries
No new runtime libraries. XLSX, PDF and PST writers are implemented in the project. Bundled fonts: DejaVu Sans (Bitstream Vera licence). Test-only: `DocumentFormat.OpenXml` (XLSX schema validation); CI-only: `libpff-python` (reads the generated PST files).

## 5. Migrations
`20261211220000_AddExportJobs`: tables `ExportJobs`, `ExportTemplates`, columns `AppUsers.ExportFormats` (default EML+MSG) and `UserGroups.ExportFormats`. Down drops them.

## 6. Test results
All automated tests of the build pass, including export tests for CSV/XLSX (columns, formula injection, XLSX schema validity), EML/MSG, PDF (structure, Polish text extraction, options, attachments, safe HTML), PST (structure, split, 1200 messages, 9 MB attachment, libpff read-back), permissions (user, group, revoke during a run), isolation between users, cancel, limits, retention cleanup, path traversal, templates and audit.

## 7. PST and Outlook
The PST files were read back successfully with libpff. **Opening in Microsoft Outlook was not tested and is not confirmed.**

## 8. Limitations
PDF: text only (HTML as plain text, no images), characters missing from DejaVu show as `?`, 2000 messages per combined PDF. PST: no categories or RTF, at most 300 attachments per message, attachments over 200 MB skipped. Relay server/policy columns are not stored so they are not exported. The legacy `GET api/messages/{id}/download` is not gated by `EXPORT_EML`. The wizard UI has not been exercised in a browser by automated tests. XLSX not opened in Excel.

## 9. Usage
Message list: Export button or right-click Export. API: `POST /api/exports` and the other endpoints in [export.md](export.md).

## 10. Configuration
`ExportRetentionHours` (24), `ExportMaxMessages` (100000), `ExportMaxConcurrentJobs` (2); per-request `pstMaxSizeMb`; permissions under Export access.
