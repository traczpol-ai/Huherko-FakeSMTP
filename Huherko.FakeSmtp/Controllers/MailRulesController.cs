using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NSwag.Annotations;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.MailRules;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-060: reguły poczty zalogowanego użytkownika. Każdy zarządza wyłącznie własnymi regułami, a reguły działają tylko
    /// na jego widok poczty (foldery, stan przeczytania, ważność, kategorie, indywidualne usunięcie).
    /// </summary>
    [Route("api/mail/rules")]
    [ApiController]
    [Authorize]
    public class MailRulesController : ControllerBase
    {
        private readonly IUserMailRuleService rules;

        public MailRulesController(IUserMailRuleService rules)
        {
            this.rules = rules;
        }

        private Guid CurrentUser() => AppAuth.GetUserId(User) ?? throw new UnauthorizedAccessException();

        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(IReadOnlyList<MailRuleView>), Description = "")]
        public async Task<IReadOnlyList<MailRuleView>> List() => await rules.ListAsync(CurrentUser(), HttpContext.RequestAborted);

        [HttpPost]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MailRuleView), Description = "")]
        public async Task<IActionResult> Create([FromBody] MailRuleInput input) =>
            ToResult(await rules.CreateAsync(CurrentUser(), input, HttpContext.RequestAborted));

        [HttpPut("{id}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MailRuleView), Description = "")]
        public async Task<IActionResult> Update(Guid id, [FromBody] MailRuleInput input) =>
            ToResult(await rules.UpdateAsync(CurrentUser(), id, input, HttpContext.RequestAborted));

        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(Guid id) => ToResult(await rules.DeleteAsync(CurrentUser(), id, HttpContext.RequestAborted));

        /// <summary>Dry run: shows which of the latest messages of the user match the rule (changes nothing).</summary>
        [HttpPost("test")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MailRuleTestResult), Description = "")]
        public async Task<IActionResult> Test([FromBody] MailRuleInput input)
        {
            MailRuleTestResult result = await rules.TestAsync(CurrentUser(), input, HttpContext.RequestAborted);
            return result.Outcome == MailRuleOutcome.Succeeded ? Ok(result) : BadRequest(new ProblemDetails { Title = string.Join(" ", result.Errors), Status = 400 });
        }

        /// <summary>Runs a saved rule on the latest messages of the user (changes the own view).</summary>
        [HttpPost("{id}/run")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MailRuleRunResult), Description = "")]
        public async Task<IActionResult> Run(Guid id)
        {
            MailRuleRunResult result = await rules.RunAsync(CurrentUser(), id, HttpContext.RequestAborted);
            return result.Outcome == MailRuleOutcome.Succeeded ? Ok(result) : NotFound(new ProblemDetails { Title = string.Join(" ", result.Errors), Status = 404 });
        }

        /// <summary>
        /// Values of a message for a new rule (sender, domain, subject, recipients); 404 when the message is not
        /// visible.
        /// </summary>
        [HttpGet("from-message/{messageId}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MailRuleDraft), Description = "")]
        public async Task<IActionResult> FromMessage(Guid messageId)
        {
            MailRuleDraft draft = await rules.DraftFromMessageAsync(CurrentUser(), messageId, HttpContext.RequestAborted);
            return draft == null ? NotFound(new ProblemDetails { Title = "Message not found", Status = 404 }) : Ok(draft);
        }

        private IActionResult ToResult(MailRuleResult result)
        {
            switch (result.Outcome)
            {
                case MailRuleOutcome.Succeeded:
                    return result.Rule != null ? Ok(result.Rule) : Ok();
                case MailRuleOutcome.NotFound:
                    return NotFound(new ProblemDetails { Title = result.Errors[0], Status = 404 });
                case MailRuleOutcome.Conflict:
                    return Conflict(new ProblemDetails { Title = result.Errors[0], Status = 409 });
                default:
                    return BadRequest(new ProblemDetails { Title = string.Join(" ", result.Errors), Status = 400 });
            }
        }
    }
}
