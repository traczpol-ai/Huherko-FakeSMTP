using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Reguły dostępu użytkownika do wiadomości (etap 10a, ADR-027). Wyłącznie dla roli Administrator; zmiany wymagają
    /// nagłówka antiforgery (globalny <see cref="CookieAntiforgeryFilter"/>). Błędy walidacji = <c>400
    /// ValidationProblemDetails</c> z nazwą pola (np. <c>rules[0].value</c>). Zmiana działa od następnego żądania
    /// Web/IMAP/POP3 (zakres nie jest cache'owany).
    /// </summary>
    [Route("api/admin/users/{id:guid}/access-rules")]
    [ApiController]
    // O2 (ADR-042): konta i reguły ACL tylko z sesji przeglądarki; wyciek tokenu API nie pozwala utworzyć trwałego konta ani zmienić zakresów.
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminAccessRulesController : ControllerBase
    {
        private readonly IAccessRuleAdministrationService rules;
        private readonly INotificationsSender notifications;

        public AdminAccessRulesController(IAccessRuleAdministrationService rules, INotificationsSender notifications)
        {
            this.rules = rules;
            this.notifications = notifications;
        }

        /// <summary>Types of rules (for forms and automation).</summary>
        [HttpGet("/api/admin/access-rule-types")]
        public IReadOnlyList<string> Types() => AccessRuleAdministrationService.RuleTypeNames;

        [HttpGet]
        public async Task<ActionResult<AccessRulesView>> Get(Guid id)
        {
            NoStore();
            AccessRulesView view = await rules.GetAsync(id, HttpContext.RequestAborted);
            return view == null ? NotFoundUser() : view;
        }

        /// <summary>
        /// Replaces all groups and rules of the user. Body: { "rules": [...] } (one OR group) or { "groups": [...] };
        /// optionally expectedVersion from reading (409 when somebody else changed them).
        /// </summary>
        [HttpPut]
        public async Task<IActionResult> Replace(Guid id, [FromBody] AccessRulesInput input)
        {
            NoStore();
            AccessRulesResult result = await rules.ReplaceAsync(AppAuth.GetUserId(User) ?? Guid.Empty, id, input, HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                return ToError(result);
            }

            await notifications.OnUserScopeChanged(id);
            return Ok(result.Rules);
        }

        public class ExpressionBody
        {
            public string Expression { get; set; }
            public string ExpectedVersion { get; set; }
        }

        /// <summary>the saved rules as a text expression (only enabled rules). Empty text = no rules.</summary>
        [HttpGet("expression")]
        public async Task<ActionResult<object>> GetExpression(Guid id)
        {
            NoStore();
            AccessRulesView view = await rules.GetAsync(id, HttpContext.RequestAborted);
            if (view == null)
            {
                return NotFoundUser();
            }

            AccessRuleGroupSnapshot root = AccessExpressionConverter.FromView(view);
            return new { expression = root == null ? string.Empty : AccessExpression.Format(root), version = view.Version };
        }

        /// <summary>
        /// replaces the rules of the user with a text expression (same validation, audit and scope as saving the form).
        /// A wrong expression changes nothing (400 with the position of the error).
        /// </summary>
        [HttpPut("expression")]
        public async Task<IActionResult> ReplaceFromExpression(Guid id, [FromBody] ExpressionBody body)
        {
            NoStore();
            AccessExpressionResult parsed = AccessExpression.Parse(body?.Expression);
            if (!parsed.Succeeded)
            {
                return BadRequest(new { errors = parsed.Errors.Select(e => $"Position {e.Position}: {e.Message}").ToArray(), details = parsed.Errors });
            }

            return await Replace(id, AccessExpressionConverter.ToInput(parsed.Root, body.ExpectedVersion));
        }

        /// <summary>"What the user sees" with the saved rules.</summary>
        [HttpGet("preview")]
        public async Task<IActionResult> Preview(Guid id)
        {
            NoStore();
            AccessRulesResult result = await rules.PreviewAsync(id, null, HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Preview) : ToError(result);
        }

        /// <summary>"What the user would see" with the given rules (without saving).</summary>
        [HttpPost("preview")]
        public async Task<IActionResult> PreviewProposed(Guid id, [FromBody] AccessRulesInput input)
        {
            NoStore();
            AccessRulesResult result = await rules.PreviewAsync(id, input ?? new AccessRulesInput(), HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Preview) : ToError(result);
        }

        private IActionResult ToError(AccessRulesResult result)
        {
            switch (result.Outcome)
            {
                case AccessRulesOutcome.NotFound:
                    return NotFoundUser();
                case AccessRulesOutcome.Conflict:
                    return Conflict(new ValidationProblemDetails(result.Errors)
                    {
                        Title = "The rules have changed since they were read.",
                        Status = 409,
                    });
                default:
                    return BadRequest(new ValidationProblemDetails(result.Errors)
                    {
                        Title = "Invalid access rules.",
                        Status = 400,
                    });
            }
        }

        private NotFoundObjectResult NotFoundUser() =>
            NotFound(new AccountController.ErrorResponse { Errors = new[] { "The user does not exist." } });

        private void NoStore()
        {
            Response.Headers.CacheControl = "no-store";
        }
    }
}
