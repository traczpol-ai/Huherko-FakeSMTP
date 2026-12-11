using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-054: walidacja i test tekstowych wyrażeń reguł dostępu na danych przykładowych. Nic nie jest zapisywane
    /// ani wykonywane poza dopasowaniem predykatu; tylko Administrator w sesji przeglądarki.
    /// </summary>
    [Route("api/admin/access-expressions")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminAccessExpressionsController : ControllerBase
    {
        private readonly IMessageAccessService access;
        private readonly FakeSmtpDbContext dbContext;

        public AdminAccessExpressionsController(IMessageAccessService access, FakeSmtpDbContext dbContext)
        {
            this.access = access;
            this.dbContext = dbContext;
        }

        public class ExpressionRequest
        {
            public string Expression { get; set; }
            public List<AccessSampleMessage> Samples { get; set; }
        }

        public sealed class ExpressionResponse
        {
            public bool Valid { get; init; }
            public IReadOnlyList<AccessExpressionError> Errors { get; init; } = Array.Empty<AccessExpressionError>();

            /// <summary>Wyrażenie w postaci kanonicznej (znormalizowane wartości, jawne nawiasy).</summary>
            public string Normalized { get; init; }

            public IReadOnlyList<bool> Matches { get; init; } = Array.Empty<bool>();
        }

        /// <summary>Sprawdza wyrażenie i opcjonalnie wskazuje, które z przykładowych wiadomości by dopasowało.</summary>
        [HttpPost("test")]
        public async Task<ActionResult<ExpressionResponse>> Test([FromBody] ExpressionRequest request)
        {
            Response.Headers.CacheControl = "no-store";
            AccessExpressionResult parsed = AccessExpression.Parse(request?.Expression);
            if (!parsed.Succeeded)
            {
                return new ExpressionResponse { Valid = false, Errors = parsed.Errors };
            }

            var samples = request.Samples ?? new List<AccessSampleMessage>();
            if (samples.Count > AccessExpressionTester.MaxSamples)
            {
                return BadRequest(new { errors = new[] { $"At most {AccessExpressionTester.MaxSamples} sample messages are allowed." } });
            }

            var problems = await AclObjectReferenceCheck.FindProblemsAsync(dbContext, parsed.Root, HttpContext.RequestAborted);
            if (problems.Count > 0)
            {
                return new ExpressionResponse { Valid = false, Errors = problems.Select(p => new AccessExpressionError(1, p)).ToList() };
            }

            var expanded = await AclObjectExpander.ExpandAsync(dbContext, new[] { parsed.Root }, HttpContext.RequestAborted);
            var predicate = access.GetScopePredicate(AccessPrincipal.User(Guid.NewGuid(), expanded));
            var matches = new List<bool>();
            foreach (var sample in samples)
            {
                try
                {
                    matches.Add(AccessExpressionTester.Matches(predicate, AccessExpressionTester.BuildMessage(sample ?? new AccessSampleMessage())));
                }
                catch (ArgumentException e)
                {
                    return BadRequest(new { errors = new[] { e.Message } });
                }
                catch (FormatException)
                {
                    return BadRequest(new { errors = new[] { "A sample address is not a valid IP address." } });
                }
            }

            return new ExpressionResponse { Valid = true, Normalized = AccessExpression.Format(parsed.Root), Matches = matches };
        }
    }
}
