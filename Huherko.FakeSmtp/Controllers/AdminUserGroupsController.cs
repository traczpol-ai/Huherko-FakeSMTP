using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-053: grupy użytkowników. Tylko Administrator w sesji przeglądarki (jak konta i reguły ACL);
    /// żądania zmieniające stan wymagają antiforgery (globalny filtr).
    /// </summary>
    [Route("api/admin/user-groups")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminUserGroupsController : ControllerBase
    {
        private readonly IUserGroupAdministrationService groups;
        private readonly IAccessRuleAdministrationService rules;
        private readonly INotificationsSender notifications;

        public AdminUserGroupsController(IUserGroupAdministrationService groups, IAccessRuleAdministrationService rules, INotificationsSender notifications)
        {
            this.groups = groups;
            this.rules = rules;
            this.notifications = notifications;
        }

        public class UserGroupRequest
        {
            public string Name { get; set; }
            public string Description { get; set; }
            public bool? IsEnabled { get; set; }
            public bool? CanMarkMessagesRead { get; set; }
            public bool? CanDeleteMessages { get; set; }
            public bool? CanViewAllRecipients { get; set; }
            public List<Guid> MemberIds { get; set; }
        }

        [HttpGet]
        public async Task<IReadOnlyList<UserGroupView>> List()
        {
            Response.Headers.CacheControl = "no-store";
            return await groups.ListAsync(HttpContext.RequestAborted);
        }

        [HttpGet("{id:long}")]
        public async Task<ActionResult<UserGroupView>> Get(long id)
        {
            Response.Headers.CacheControl = "no-store";
            var group = await groups.GetAsync(id, HttpContext.RequestAborted);
            return group == null ? NotFound() : group;
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] UserGroupRequest request)
        {
            Response.Headers.CacheControl = "no-store";
            var result = await groups.CreateAsync(ActorId, ToCommand(request), HttpContext.RequestAborted);
            return result.Succeeded ? CreatedAtAction(nameof(Get), new { id = result.Group.Id }, result.Group) : ToError(result);
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UserGroupRequest request)
        {
            Response.Headers.CacheControl = "no-store";
            var before = await groups.GetAsync(id, HttpContext.RequestAborted);
            var result = await groups.UpdateAsync(ActorId, id, ToCommand(request), HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                return ToError(result);
            }

            // Zakres (reguły grupy) i uprawnienia członków mogły się zmienić: odświeżamy dawnych i obecnych członków.
            await NotifyMembers((before?.Members ?? new List<UserGroupMemberView>()).Concat(result.Group.Members));
            return Ok(result.Group);
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id)
        {
            Response.Headers.CacheControl = "no-store";
            var before = await groups.GetAsync(id, HttpContext.RequestAborted);
            var result = await groups.DeleteAsync(ActorId, id, HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                return ToError(result);
            }

            await NotifyMembers(before?.Members ?? new List<UserGroupMemberView>());
            return NoContent();
        }

        public class ExpressionBody
        {
            public string Expression { get; set; }
            public string ExpectedVersion { get; set; }
        }

        /// <summary>
        /// access rules of the group (they apply to all members of an enabled group and are combined by OR with their
        /// own rules).
        /// </summary>
        [HttpGet("{id:long}/access-rules")]
        public async Task<ActionResult<AccessRulesView>> GetRules(long id)
        {
            Response.Headers.CacheControl = "no-store";
            AccessRulesView view = await rules.GetForGroupAsync(id, HttpContext.RequestAborted);
            return view == null ? NotFound() : view;
        }

        [HttpPut("{id:long}/access-rules")]
        public async Task<IActionResult> ReplaceRules(long id, [FromBody] AccessRulesInput input)
        {
            Response.Headers.CacheControl = "no-store";
            AccessRulesResult result = await rules.ReplaceForGroupAsync(ActorId, id, input, HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                return result.Outcome switch
                {
                    AccessRulesOutcome.NotFound => NotFound(),
                    AccessRulesOutcome.Conflict => Conflict(new ValidationProblemDetails(result.Errors) { Title = "The rules have changed since they were read.", Status = 409 }),
                    _ => BadRequest(new ValidationProblemDetails(result.Errors) { Title = "Invalid access rules.", Status = 400 }),
                };
            }

            UserGroupView group = await groups.GetAsync(id, HttpContext.RequestAborted);
            await NotifyMembers(group?.Members ?? new List<UserGroupMemberView>());

            return Ok(result.Rules);
        }

        [HttpGet("{id:long}/access-rules/expression")]
        public async Task<ActionResult<object>> GetRulesExpression(long id)
        {
            Response.Headers.CacheControl = "no-store";
            AccessRulesView view = await rules.GetForGroupAsync(id, HttpContext.RequestAborted);
            if (view == null)
            {
                return NotFound();
            }

            AccessRuleGroupSnapshot root = AccessExpressionConverter.FromView(view);
            return new { expression = root == null ? string.Empty : AccessExpression.Format(root), version = view.Version };
        }

        [HttpPut("{id:long}/access-rules/expression")]
        public async Task<IActionResult> ReplaceRulesFromExpression(long id, [FromBody] ExpressionBody body)
        {
            Response.Headers.CacheControl = "no-store";
            AccessExpressionResult parsed = AccessExpression.Parse(body?.Expression);
            if (!parsed.Succeeded)
            {
                return BadRequest(new { errors = parsed.Errors.Select(e => $"Position {e.Position}: {e.Message}").ToArray(), details = parsed.Errors });
            }

            return await ReplaceRules(id, AccessExpressionConverter.ToInput(parsed.Root, body.ExpectedVersion));
        }

        private async Task NotifyMembers(IEnumerable<UserGroupMemberView> members)
        {
            foreach (Guid userId in members.Select(m => m.UserId).Distinct())
            {
                await notifications.OnUserScopeChanged(userId);
            }
        }

        private Guid ActorId => AppAuth.GetUserId(User) ?? Guid.Empty;

        private static UserGroupCommand ToCommand(UserGroupRequest r) => r == null ? null : new UserGroupCommand
        {
            Name = r.Name, Description = r.Description, IsEnabled = r.IsEnabled,
            CanMarkMessagesRead = r.CanMarkMessagesRead, CanDeleteMessages = r.CanDeleteMessages,
            CanViewAllRecipients = r.CanViewAllRecipients, MemberIds = r.MemberIds,
        };

        private IActionResult ToError(UserGroupResult result)
        {
            return result.Outcome switch
            {
                UserGroupOutcome.NotFound => NotFound(),
                UserGroupOutcome.DuplicateName => Conflict(new { errors = result.Errors }),
                _ => BadRequest(new { errors = result.Errors }),
            };
        }
    }
}
