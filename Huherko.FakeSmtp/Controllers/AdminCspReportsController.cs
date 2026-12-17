using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Server.Html;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>RA-009: download (and clearing) of the file with Content-Security-Policy violations reported by browsers. Administrator only.</summary>
    [Route("api/admin/csp-reports")]
    [ApiController]
    [Authorize(Policy = AppAuth.AdminOnlyPolicy)]
    public class AdminCspReportsController : ControllerBase
    {
        private readonly CspReportFile file;

        public AdminCspReportsController(CspReportFile file)
        {
            this.file = file;
        }

        [HttpGet]
        public IActionResult Download()
        {
            Response.Headers.CacheControl = "no-store";
            return File(Encoding.UTF8.GetBytes(file.ReadAll()), "text/plain; charset=utf-8", CspReportFile.FileName);
        }

        [HttpDelete]
        public IActionResult Clear()
        {
            file.Clear();
            return NoContent();
        }
    }
}
