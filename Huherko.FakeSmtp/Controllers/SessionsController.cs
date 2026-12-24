using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NSwag.Annotations;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server;
using Session = Huherko.FakeSmtp.DbModel.Session;

namespace Huherko.FakeSmtp.Controllers
{
    [Route("api/[controller]")]
    [Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)] // etap 4: tylko Administrator
    [ApiController]
    [UseEtagFilterAttribute]
    public class SessionsController : Controller
    {
        private readonly FakeSmtpDbContext dbContext;
        private readonly IFakeSmtpServer server;

        public SessionsController(FakeSmtpDbContext dbContext, IFakeSmtpServer server)
        {
            this.dbContext = dbContext;
            this.server = server;
        }

        /// <summary>
        /// Gets a a list of SMTP session summaries (without the details).
        /// </summary>
        /// <param name="page">The page number to get</param>
        /// <param name="pageSize">Maximum number of items to get</param>
        /// <param name="days">Optional: only sessions started in the last N days (1-365)</param>
        /// <param name="from">Optional: only sessions started at or after this time</param>
        /// <param name="to">Optional: only sessions started at or before this time</param>
        /// <returns></returns>
        [HttpGet]
        public PagedResult<SessionSummary> GetSummaries(int page = 1, int pageSize = 5, int? days = null, DateTime? from = null, DateTime? to = null)
        {
            var query = dbContext.Sessions.AsNoTracking();
            if (days.HasValue)
            {
                DateTime cutoff = DateTime.UtcNow.AddDays(-Math.Clamp(days.Value, 1, 365));
                query = query.Where(x => x.StartDate >= cutoff);
            }
            if (from.HasValue)
            {
                DateTime f = from.Value.ToUniversalTime();
                query = query.Where(x => x.StartDate >= f);
            }
            if (to.HasValue)
            {
                DateTime t = to.Value.ToUniversalTime();
                query = query.Where(x => x.StartDate <= t);
            }

            return query.OrderByDescending(x => x.StartDate)
                .Select(m => new SessionSummary(m)).GetPaged(page, pageSize);
        }

        /// <summary>
        /// Gets the details for the specified session.
        /// This does not include the session log - <see cref="GetSessionLog"/>. 
        /// </summary>
        /// <param name="id">The ID of the session to get</param>
        /// <returns></returns>
        [HttpGet("{id}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ApiModel.Session), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the session does not exist")]
        public ActionResult<ApiModel.Session> GetSession(Guid id)
        {
            Session result = dbContext.Sessions.AsNoTracking().SingleOrDefault(m => m.Id == id);
            // Etap 6: brak sesji = 404 zamiast wyjątku 500.
            if (result == null) return NotFound();
            return new ApiModel.Session(result);
        }

        /// <summary>
        /// Gets the session log for the specified session.
        /// </summary>
        /// <param name="id">The ID for the session to get.</param>
        /// <returns></returns>
        /// 
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the session does not exist")]
        [HttpGet("{id}/log")]
        public ActionResult<string> GetSessionLog(Guid id)
        {
            Session result = dbContext.Sessions.AsNoTracking().SingleOrDefault(m => m.Id == id);
            if (result == null) return NotFound();
            return result.Log;
        }

        /// <summary>
        /// Deletes the specified session.
        /// </summary>
        /// <param name="id">The ID of the session to delete.</param>
        /// <returns></returns>
        [HttpDelete("{id}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.Conflict, typeof(ProblemDetails), Description = "If the client of the session is still connected")]
        public async Task<ActionResult> Delete(Guid id)
        {
            if (server.IsSessionActive(id))
            {
                // S11-013: deleting the row of a connected client made the rest of its session fail.
                return Conflict(new ProblemDetails { Title = "The session is still active", Detail = "Wait until the client disconnects." });
            }

            await server.DeleteSession(id);
            return Ok();
        }

        /// <summary>
        /// Deletes all sessions.
        /// </summary>
        /// <returns></returns>
        [HttpDelete("*")]
        public async Task DeleteAll()
        {
            await server.DeleteAllSessions();
        }
    }
}