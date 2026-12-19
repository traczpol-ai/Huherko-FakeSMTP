using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NSwag.Annotations;
using Huherko.FakeSmtp.Data;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Stage 10 (observability): anonymous liveness and readiness probe for load balancers, Docker HEALTHCHECK and monitoring.
    /// It reveals nothing but the overall status: 200 when the process answers and the database can be reached, 503 otherwise.
    /// </summary>
    [Route("api/health")]
    [ApiController]
    [AllowAnonymous]
    public class HealthController : ControllerBase
    {
        private readonly FakeSmtpDbContext dbContext;
        private readonly Huherko.FakeSmtp.Server.IFakeSmtpServer smtpServer;

        public HealthController(FakeSmtpDbContext dbContext, Huherko.FakeSmtp.Server.IFakeSmtpServer smtpServer)
        {
            this.dbContext = dbContext;
            this.smtpServer = smtpServer;
        }

        public sealed class HealthStatus
        {
            /// <summary>ok, degraded (the process and database work but no SMTP listener is running) or unavailable (database unreachable).</summary>
            public string Status { get; init; }

            /// <summary>running or stopped: whether any SMTP listener accepts connections (an administrator can stop it on purpose).</summary>
            public string Smtp { get; init; }
        }

        /// <summary>
        /// Returns 200 with status ok or degraded, or 503 with status unavailable. A stopped SMTP listener (administrator's choice, or a
        /// port that could not be bound at start) is reported as degraded but stays 200, so a Docker HEALTHCHECK does not restart a
        /// container whose SMTP server was stopped on purpose.
        /// </summary>
        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(HealthStatus), Description = "The process runs and the database answers")]
        [SwaggerResponse(System.Net.HttpStatusCode.ServiceUnavailable, typeof(HealthStatus), Description = "The database cannot be reached")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<ActionResult<HealthStatus>> Get(CancellationToken cancellationToken)
        {
            bool database;
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                database = await dbContext.Database.CanConnectAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                database = false;
            }

            string smtp = smtpServer.IsRunning ? "running" : "stopped";
            if (!database)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new HealthStatus { Status = "unavailable", Smtp = smtp });
            }

            return new HealthStatus { Status = smtpServer.IsRunning ? "ok" : "degraded", Smtp = smtp };
        }
    }
}
