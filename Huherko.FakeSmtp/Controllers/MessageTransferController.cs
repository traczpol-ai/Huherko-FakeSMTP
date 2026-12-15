using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSwag.Annotations;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Transfer;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-061: import (.eml, .msg) i eksport (.eml, .msg) wiadomości. Import nadaje dostęp wskazanym użytkownikom i grupom
    /// (domyślnie tylko importującemu i administratorowi), eksport zwraca wyłącznie wiadomości z zakresu wywołującego.
    /// </summary>
    [Route("api/messages")]
    [ApiController]
    [Authorize]
    public class MessageTransferController : ControllerBase
    {
        public const int MaxImportFiles = 100;
        public const long MaxImportRequestBytes = 200L * 1024 * 1024;
        public const int MaxExportMessages = 200;

        private readonly IMessageImportService importService;
        private readonly IMessageAccessService accessService;
        private readonly IMessageExportService exportService;
        private readonly IAuditLog audit;
        private readonly Huherko.FakeSmtp.Server.Export.IExportJobService exportPermissions;

        public MessageTransferController(IMessageImportService importService, IMessageAccessService accessService, IMessageExportService exportService, IAuditLog audit = null,
            Huherko.FakeSmtp.Server.Export.IExportJobService exportPermissions = null)
        {
            this.exportPermissions = exportPermissions;
            this.importService = importService;
            this.accessService = accessService;
            this.exportService = exportService;
            this.audit = audit ?? NullAuditLog.Instance;
        }

        public sealed class ExportRequest
        {
            public Guid[] Ids { get; set; }

            /// <summary><c>eml</c> (domyślnie) albo <c>msg</c>.</summary>
            public string Format { get; set; }
        }

        public sealed class ImportResponse
        {
            public IReadOnlyList<ImportFileResult> Results { get; set; }
            public int Imported { get; set; }
            public int Failed { get; set; }
        }

        /// <summary>Użytkownicy i grupy, którym można nadać dostęp przy imporcie (tylko aktywni, same nazwy).</summary>
        [HttpGet("import/targets")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ImportTargets), Description = "")]
        public async Task<ImportTargets> Targets() => await importService.GetTargetsAsync(HttpContext.RequestAborted);

        /// <summary>
        /// Importuje jeden lub wiele plików .eml i .msg. Dostęp dostają wskazani użytkownicy i grupy; gdy nikogo nie wskazano,
        /// wiadomość widzi tylko importujący i administrator. Każdy plik jest walidowany osobno; błąd jednego nie wstrzymuje reszty.
        /// </summary>
        [HttpPost("import")]
        [RequestSizeLimit(MaxImportRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxImportRequestBytes)]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ImportResponse), Description = "")]
        public async Task<IActionResult> Import([FromForm] List<IFormFile> files, [FromForm] List<Guid> userIds, [FromForm] List<long> groupIds,
            [FromForm] string mailbox = null, [FromForm] string folder = null)
        {
            if (files == null || files.Count == 0)
            {
                return BadRequest(new ProblemDetails { Title = "No files were uploaded.", Status = 400 });
            }

            if (files.Count > MaxImportFiles)
            {
                return BadRequest(new ProblemDetails { Title = $"At most {MaxImportFiles} files per import.", Status = 400 });
            }

            AccessPrincipal principal = await accessService.GetPrincipalAsync(User, HttpContext.RequestAborted);
            if (principal.UserId == null)
            {
                return Forbid();
            }

            var options = new ImportOptions { UserIds = userIds ?? new List<Guid>(), GroupIds = groupIds ?? new List<long>(), Mailbox = mailbox, Folder = folder };
            var results = new List<ImportFileResult>();
            foreach (IFormFile file in files)
            {
                if (file.Length > MessageImportService.MaxFileBytes)
                {
                    results.Add(new ImportFileResult { FileName = Path.GetFileName(file.FileName), Error = $"The file is larger than {MessageImportService.MaxFileBytes / (1024 * 1024)} MB." });
                    continue;
                }

                using var buffer = new MemoryStream();
                await file.CopyToAsync(buffer, HttpContext.RequestAborted);
                results.Add(await importService.ImportAsync(principal, file.FileName, buffer.ToArray(), options, HttpContext.RequestAborted));
            }

            return Ok(new ImportResponse { Results = results, Imported = results.Count(r => r.Success), Failed = results.Count(r => !r.Success) });
        }

        /// <summary>Pobiera jedną wiadomość jako plik Outlook .msg.</summary>
        [HttpGet("{id}/msg")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(FileStreamResult), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist or is not available to you")]
        public async Task<IActionResult> DownloadMsg(Guid id) => await ExportAsync(new[] { id }, "msg");

        /// <summary>
        /// Eksportuje wiadomości z zakresu użytkownika jako .eml albo .msg: jedna wiadomość jako plik, kilka jako archiwum ZIP.
        /// </summary>
        [HttpPost("export")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(FileStreamResult), Description = "")]
        public async Task<IActionResult> Export([FromBody] ExportRequest request)
        {
            if (request?.Ids == null || request.Ids.Length == 0 || request.Ids.Length > MaxExportMessages)
            {
                return BadRequest(new ProblemDetails { Title = $"Provide between 1 and {MaxExportMessages} message ids.", Status = 400 });
            }

            string format = (request.Format ?? "eml").Trim().ToLowerInvariant();
            if (format != "eml" && format != "msg")
            {
                return BadRequest(new ProblemDetails { Title = "Format must be 'eml' or 'msg'.", Status = 400 });
            }

            return await ExportAsync(request.Ids.Distinct().ToArray(), format);
        }

        private async Task<IActionResult> ExportAsync(Guid[] ids, string format)
        {
            AccessPrincipal principal = await accessService.GetPrincipalAsync(User, HttpContext.RequestAborted);
            if (principal.UserId == null)
            {
                return Forbid();
            }

            // ADR-064: EXPORT_EML i EXPORT_MSG (domyślnie nadane wszystkim istniejącym kontom, więc dotychczasowe pobieranie działa).
            if (exportPermissions != null)
            {
                var needed = format == "msg" ? Huherko.FakeSmtp.Server.Export.ExportFormats.Msg : Huherko.FakeSmtp.Server.Export.ExportFormats.Eml;
                var granted = await exportPermissions.GetPermissionsAsync(principal.UserId.Value, HttpContext.RequestAborted);
                if (!Huherko.FakeSmtp.Server.Export.ExportPermissions.Allows(granted, needed))
                {
                    await audit.RecordAsync(new AuditEntry(AuditActions.ExportDenied, AuditOutcome.Denied).With("format", format).With("reason", "format"), HttpContext.RequestAborted);
                    return StatusCode(StatusCodes.Status403Forbidden, new ProblemDetails { Title = "You do not have the EXPORT_" + format.ToUpperInvariant() + " permission.", Status = 403 });
                }
            }

            ExportResult result = await exportService.PrepareAsync(principal, ids, format, HttpContext.RequestAborted);
            switch (result.Outcome)
            {
                case ExportOutcome.NotFound:
                    return NotFound(new ProblemDetails { Title = "Message not found", Status = 404 });
                case ExportOutcome.TooLarge:
                    return StatusCode(StatusCodes.Status413PayloadTooLarge, new ProblemDetails { Title = "The selected messages are too large to export at once. Select fewer messages.", Status = 413 });
                case ExportOutcome.ConversionFailed:
                    return Problem(title: "A message could not be converted to .msg.", statusCode: StatusCodes.Status500InternalServerError);
            }

            var files = result.Files.Select(f => (f.Name, f.Content)).ToList();
            await AdminMessageReadAudit.RecordAsync(accessService, audit, principal, result.Files.Select(f => f.Id).ToArray(),
                AdminMessageReadAudit.Kinds.Export, cancellationToken: HttpContext.RequestAborted);
            await audit.RecordAsync(new AuditEntry(AuditActions.MessageExported)
                .Target(AuditTargets.Message, result.Files.Count == 1 ? (object)result.Files[0].Id : null, result.Files.Count == 1 ? result.Files[0].Subject : null)
                .With("format", format)
                .With("count", files.Count)
                .With("requested", ids.Length), HttpContext.RequestAborted);

            Server.Html.ContentSecurityHeaders.ApplyNoSniff(Response);
            if (files.Count == 1)
            {
                string contentType = format == "msg" ? "application/vnd.ms-outlook" : "message/rfc822";
                return File(files[0].Content, contentType, files[0].Name);
            }

            using var zipStream = new MemoryStream();
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, content) in files)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                    using Stream target = entry.Open();
                    await target.WriteAsync(content, HttpContext.RequestAborted);
                }
            }

            return File(zipStream.ToArray(), "application/zip", $"messages-{format}.zip");
        }
    }
}
