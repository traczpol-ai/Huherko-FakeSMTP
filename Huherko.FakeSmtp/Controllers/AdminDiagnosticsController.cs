using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Server.Diagnostics;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Retention;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>Diagnostyka i ręczne uruchomienie retencji (etap 14, ADR-034). Tylko Administrator.</summary>
    [Route("api/admin/diagnostics")]
    [ApiController]
    [Authorize(Policy = AppAuth.AdminOnlyPolicy)]
    public class AdminDiagnosticsController : ControllerBase
    {
        private readonly DiagnosticsService diagnostics;
        private readonly RetentionRunner retention;

        public AdminDiagnosticsController(DiagnosticsService diagnostics, RetentionRunner retention)
        {
            this.diagnostics = diagnostics;
            this.retention = retention;
        }

        [HttpGet]
        public async Task<DiagnosticsReport> Get()
        {
            NoStore();
            return await diagnostics.GetReportAsync(HttpContext.RequestAborted);
        }

        /// <summary><c>PRAGMA quick_check</c> bazy SQLite.</summary>
        [HttpPost("integrity-check")]
        public async Task<IntegrityCheckResult> IntegrityCheck()
        {
            NoStore();
            return await diagnostics.QuickCheckAsync(HttpContext.RequestAborted);
        }

        /// <summary>Przebieg retencji teraz (z tymi samymi zasadami co zadanie w tle). Usunięcia trafiają do audytu.</summary>
        [HttpPost("retention/run")]
        public async Task<RetentionRunResult> RunRetention()
        {
            NoStore();
            // Bez tokenu żądania: przerwane połączenie nie przerywa przebiegu w połowie.
            return await retention.RunAsync("manual", User?.Identity?.Name, System.Threading.CancellationToken.None);
        }

        private void NoStore()
        {
            Response.Headers.CacheControl = "no-store";
        }
    }
}
