using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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

        public AdminUserGroupsController(IUserGroupAdministrationService groups)
        {
            this.groups = groups;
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
            var result = await groups.UpdateAsync(ActorId, id, ToCommand(request), HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Group) : ToError(result);
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id)
        {
            Response.Headers.CacheControl = "no-store";
            var result = await groups.DeleteAsync(ActorId, id, HttpContext.RequestAborted);
            return result.Succeeded ? NoContent() : ToError(result);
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
