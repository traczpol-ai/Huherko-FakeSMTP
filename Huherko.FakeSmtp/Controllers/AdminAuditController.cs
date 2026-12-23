using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Audit log (etap 14, ADR-033): tylko Administrator i tylko odczyt. API nie ma żadnej metody zmiany ani
    /// usuwania wpisów; starsze wpisy usuwa wyłącznie retencja audytu (osobna od retencji wiadomości).
    /// </summary>
    [Route("api/admin/audit")]
    [ApiController]
    [Authorize(Policy = AppAuth.AdminOnlyPolicy)]
    public class AdminAuditController : ControllerBase
    {
        private readonly AuditReader reader;
        private readonly IAuditLog audit;

        public AdminAuditController(AuditReader reader, IAuditLog audit)
        {
            this.reader = reader;
            this.audit = audit;
        }

        /// <summary>Entries, newest first, with filters and paging.</summary>
        [HttpGet]
        public async Task<ActionResult<AuditPage>> Search([FromQuery] AuditSearchQuery query)
        {
            NoStore();
            query ??= new AuditSearchQuery();
            var errors = query.Validate();
            if (errors.Count > 0)
            {
                return BadRequest(new ValidationProblemDetails(errors) { Status = StatusCodes.Status400BadRequest });
            }

            return await reader.SearchAsync(query, HttpContext.RequestAborted);
        }

        [HttpGet("{id:long}")]
        public async Task<ActionResult<AuditEventView>> Get(long id)
        {
            NoStore();
            AuditEventView view = await reader.GetAsync(id, HttpContext.RequestAborted);
            return view == null ? NotFound() : view;
        }

        /// <summary>Values of the filters (categories, events, outcomes, channels).</summary>
        [HttpGet("filters")]
        public AuditFilterOptions Filters()
        {
            NoStore();
            return AuditReader.FilterOptions;
        }

        /// <summary>
        /// CSV export with the same filters (without paging). The export itself is recorded in the audit log.
        /// </summary>
        [HttpGet("export")]
        public async Task<IActionResult> Export([FromQuery] AuditSearchQuery query)
        {
            NoStore();
            query ??= new AuditSearchQuery();
            query.Page = 1;
            query.PageSize = AuditSearchQuery.DefaultPageSize;
            var errors = query.Validate();
            if (errors.Count > 0)
            {
                return BadRequest(new ValidationProblemDetails(errors) { Status = StatusCodes.Status400BadRequest });
            }

            var (csv, rows, truncated) = await reader.ExportCsvAsync(query, HttpContext.RequestAborted);
            await audit.RecordAsync(new AuditEntry(AuditActions.AuditExported)
                .Target(AuditTargets.AuditLog, "audit", "Audit log")
                .With("rows", rows)
                .With("truncated", truncated)
                .With("from", query.From)
                .With("to", query.To)
                .With("category", query.Category)
                .With("action", query.Action)
                .With("outcome", query.Outcome)
                .With("actor", query.Actor)
                .With("target", query.Target));

            string fileName = $"fakesmtp-audit-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
            // BOM: Excel otwiera wtedy plik jako UTF-8.
            byte[] content = Concat(Encoding.UTF8.GetPreamble(), Encoding.UTF8.GetBytes(csv));
            return File(content, "text/csv; charset=utf-8", fileName);
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            var result = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, result, 0, a.Length);
            Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
            return result;
        }

        private void NoStore()
        {
            Response.Headers.CacheControl = "no-store";
        }
    }
}
