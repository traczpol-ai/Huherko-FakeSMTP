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
    /// Log odczytów wiadomości (ADR-088): tylko Administrator i tylko odczyt. Osobny od głównego audit logu; stare wpisy
    /// usuwa wyłącznie retencja (<c>AuditRetentionDays</c>).
    /// </summary>
    [Route("api/admin/message-reads")]
    [ApiController]
    [Authorize(Policy = AppAuth.AdminOnlyPolicy)]
    public class AdminMessageReadLogController : ControllerBase
    {
        private readonly MessageReadLogReader reader;
        private readonly IAuditLog audit;

        public AdminMessageReadLogController(MessageReadLogReader reader, IAuditLog audit)
        {
            this.reader = reader;
            this.audit = audit;
        }

        /// <summary>Reads, newest first, with filters and paging.</summary>
        [HttpGet]
        public async Task<ActionResult<MessageReadLogPage>> Search([FromQuery] MessageReadLogQuery query)
        {
            Response.Headers.CacheControl = "no-store";
            query ??= new MessageReadLogQuery();
            var errors = query.Validate();
            if (errors.Count > 0)
            {
                return BadRequest(new ValidationProblemDetails(errors) { Status = StatusCodes.Status400BadRequest });
            }

            return await reader.SearchAsync(query, HttpContext.RequestAborted);
        }

        /// <summary>Values of the filters (kinds, channels).</summary>
        [HttpGet("filters")]
        public MessageReadLogFilterOptions Filters()
        {
            Response.Headers.CacheControl = "no-store";
            return MessageReadLogReader.FilterOptions;
        }

        /// <summary>
        /// CSV export with the same filters (without paging). The export itself is recorded in the main audit log.
        /// </summary>
        [HttpGet("export")]
        public async Task<IActionResult> Export([FromQuery] MessageReadLogQuery query)
        {
            Response.Headers.CacheControl = "no-store";
            query ??= new MessageReadLogQuery();
            query.Page = 1;
            query.PageSize = MessageReadLogQuery.DefaultPageSize;
            var errors = query.Validate();
            if (errors.Count > 0)
            {
                return BadRequest(new ValidationProblemDetails(errors) { Status = StatusCodes.Status400BadRequest });
            }

            var (csv, rows, truncated) = await reader.ExportCsvAsync(query, HttpContext.RequestAborted);
            await audit.RecordAsync(new AuditEntry(AuditActions.ReadLogExported)
                .Target(AuditTargets.AuditLog, "message-reads", "Message read log")
                .With("rows", rows)
                .With("truncated", truncated)
                .With("from", query.From)
                .With("to", query.To)
                .With("actor", query.Actor)
                .With("kind", query.Kind));

            string fileName = $"fakesmtp-message-reads-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
            byte[] preamble = Encoding.UTF8.GetPreamble();
            byte[] body = Encoding.UTF8.GetBytes(csv);
            var content = new byte[preamble.Length + body.Length];
            Buffer.BlockCopy(preamble, 0, content, 0, preamble.Length);
            Buffer.BlockCopy(body, 0, content, preamble.Length, body.Length);
            return File(content, "text/csv; charset=utf-8", fileName);
        }
    }
}
