using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>ADR-055: grupy obiektów ACL (listy IP/CIDR, e-mail, domen). Tylko Administrator w sesji przeglądarki.</summary>
    [Route("api/admin/acl-objects")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminAclObjectsController : ControllerBase
    {
        private readonly IAclObjectAdministrationService objects;

        public AdminAclObjectsController(IAclObjectAdministrationService objects)
        {
            this.objects = objects;
        }

        public class AclObjectRequest
        {
            public string Name { get; set; }
            public string Description { get; set; }
            public string Kind { get; set; }
            public List<string> Entries { get; set; }
        }

        [HttpGet]
        public async Task<IReadOnlyList<AclObjectGroupView>> List()
        {
            Response.Headers.CacheControl = "no-store";
            return await objects.ListAsync(HttpContext.RequestAborted);
        }

        [HttpGet("{id:long}")]
        public async Task<ActionResult<AclObjectGroupView>> Get(long id)
        {
            Response.Headers.CacheControl = "no-store";
            var group = await objects.GetAsync(id, HttpContext.RequestAborted);
            return group == null ? NotFound() : group;
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] AclObjectRequest request)
        {
            Response.Headers.CacheControl = "no-store";
            var result = await objects.CreateAsync(ActorId, ToCommand(request), HttpContext.RequestAborted);
            return result.Succeeded ? CreatedAtAction(nameof(Get), new { id = result.Group.Id }, result.Group) : ToError(result);
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] AclObjectRequest request)
        {
            Response.Headers.CacheControl = "no-store";
            var result = await objects.UpdateAsync(ActorId, id, ToCommand(request), HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Group) : ToError(result);
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id)
        {
            Response.Headers.CacheControl = "no-store";
            var result = await objects.DeleteAsync(ActorId, id, HttpContext.RequestAborted);
            return result.Succeeded ? NoContent() : ToError(result);
        }

        private Guid ActorId => AppAuth.GetUserId(User) ?? Guid.Empty;

        private static AclObjectCommand ToCommand(AclObjectRequest r) => r == null ? null : new AclObjectCommand
        {
            Name = r.Name, Description = r.Description, Kind = r.Kind, Entries = r.Entries,
        };

        private IActionResult ToError(AclObjectResult result) => result.Outcome switch
        {
            AclObjectOutcome.NotFound => NotFound(),
            AclObjectOutcome.DuplicateName or AclObjectOutcome.InUse => Conflict(new { errors = result.Errors }),
            _ => BadRequest(new { errors = result.Errors }),
        };
    }
}
