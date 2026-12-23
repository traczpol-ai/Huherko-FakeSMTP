using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Relay;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Reguły relay definiowane przez administratora (ADR-048): co i dokąd może wyjść na zewnątrz. Brak reguł = nic
    /// nie wychodzi, także przy włączonym relay. Tylko z sesji przeglądarki administratora (jak reguły ACL, ADR-042):
    /// wyciek tokenu API nie pozwala otworzyć drogi wysyłki poczty na zewnątrz.
    /// </summary>
    [Route("api/admin/relay-rules")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminRelayRulesController : ControllerBase
    {
        private readonly IRelayRuleAdministrationService rules;

        public AdminRelayRulesController(IRelayRuleAdministrationService rules)
        {
            this.rules = rules;
        }

        /// <summary>Lists for the forms: types of conditions, actions and scopes.</summary>
        [HttpGet("types")]
        public RelayRuleTypesView Types() => new RelayRuleTypesView
        {
            ConditionTypes = RelayRuleAdministrationService.ConditionTypeNames,
            Actions = RelayRuleAdministrationService.ActionNames,
            Scopes = RelayRuleAdministrationService.ScopeNames,
        };

        [HttpGet]
        public async Task<RelayRulesView> Get()
        {
            NoStore();
            return await rules.GetAsync(HttpContext.RequestAborted);
        }

        /// <summary>
        /// Replaces the whole list of rules; the order of the list = the order of checking. Body: { "rules": [...],
        /// "expectedVersion": "..." }. An empty list removes all rules (nothing leaves the server).
        /// </summary>
        [HttpPut]
        public async Task<IActionResult> Replace([FromBody] RelayRulesInput input)
        {
            NoStore();
            RelayRulesResult result = await rules.ReplaceAsync(AppAuth.GetUserId(User) ?? System.Guid.Empty, input ?? new RelayRulesInput(),
                HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Rules) : ToError(result);
        }

        /// <summary>Check without sending: which rules match a stored message or the given data.</summary>
        [HttpPost("test")]
        public async Task<IActionResult> Test([FromBody] RelayRuleTestInput input)
        {
            NoStore();
            RelayRulesResult result = await rules.TestAsync(input, HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Test) : ToError(result);
        }

        private IActionResult ToError(RelayRulesResult result)
        {
            switch (result.Outcome)
            {
                case RelayRulesOutcome.NotFound:
                    return NotFound(new AccountController.ErrorResponse { Errors = new[] { "The message does not exist." } });
                case RelayRulesOutcome.Conflict:
                    return Conflict(new ValidationProblemDetails(result.Errors) { Title = "The relay rules have changed since they were read.", Status = 409 });
                default:
                    return BadRequest(new ValidationProblemDetails(result.Errors) { Title = "Invalid relay rules.", Status = 400 });
            }
        }

        private void NoStore()
        {
            Response.Headers.CacheControl = "no-store";
        }
    }

    public sealed class RelayRuleTypesView
    {
        public IReadOnlyList<string> ConditionTypes { get; init; }
        public IReadOnlyList<string> Actions { get; init; }
        public IReadOnlyList<string> Scopes { get; init; }
    }
}
