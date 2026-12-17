using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Server.Html;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// SA-008: receives Content-Security-Policy violation reports from the browser. Anonymous on purpose (the login page is covered too),
    /// so it stores nothing: each distinct violation becomes one sanitized log line, the body is limited to 16 KB and nothing is echoed back.
    /// </summary>
    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [ApiExplorerSettings(IgnoreApi = true)]
    [Route("csp-report")]
    public class CspReportController : ControllerBase
    {
        private static readonly CspViolationLog Violations = new();
        private readonly CspReportFile file;

        public CspReportController(CspReportFile file)
        {
            this.file = file;
        }

        [HttpPost]
        [RequestSizeLimit(CspViolationLog.MaxBodyBytes)]
        public async Task<IActionResult> Post()
        {
            if (Request.ContentLength is > CspViolationLog.MaxBodyBytes)
            {
                return StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            var buffer = new char[CspViolationLog.MaxBodyBytes + 1];
            using var reader = new StreamReader(Request.Body, Encoding.UTF8);
            int read = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            if (read <= CspViolationLog.MaxBodyBytes)
            {
                string line = Violations.Format(new string(buffer, 0, read));
                if (line != null)
                {
                    Serilog.Log.ForContext<CspReportController>().Warning("{CspViolation}", line);
                    file.Append(line);
                }
            }

            return NoContent();
        }
    }
}
