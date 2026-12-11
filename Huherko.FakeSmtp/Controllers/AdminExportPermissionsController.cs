using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NSwag.Annotations;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-064: uprawnienia EXPORT_EML, EXPORT_MSG, EXPORT_PST, EXPORT_PDF, EXPORT_CSV, EXPORT_XLSX i EXPORT_OTHER_USERS nadawane
    /// użytkownikom i grupom. Wyłącznie Administrator w sesji przeglądarki. Zmiana jest zapisywana w audycie.
    /// </summary>
    [Route("api/admin/export-permissions")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminExportPermissionsController : ControllerBase
    {
        private readonly FakeSmtpDbContext db;
        private readonly IAuditLog audit;

        public AdminExportPermissionsController(FakeSmtpDbContext db, IAuditLog audit = null)
        {
            this.db = db;
            this.audit = audit ?? NullAuditLog.Instance;
        }

        public sealed class SubjectPermissions
        {
            public string Id { get; set; }

            public string Name { get; set; }

            public string[] Permissions { get; set; }

            public bool IsAdministrator { get; set; }
        }

        public sealed class PermissionsList
        {
            public string[] AllPermissions { get; set; } = ExportFormatNames.PermissionNames;

            public List<SubjectPermissions> Users { get; set; }

            public List<SubjectPermissions> Groups { get; set; }
        }

        public sealed class PermissionsInput
        {
            public string[] Permissions { get; set; }
        }

        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(PermissionsList), Description = "")]
        public async Task<PermissionsList> List()
        {
            var users = await db.AppUsers.AsNoTracking().OrderBy(u => u.NormalizedUserName).Select(u => new { u.Id, u.UserName, u.ExportFormats, u.RoleId }).ToListAsync(HttpContext.RequestAborted);
            var groups = await db.UserGroups.AsNoTracking().OrderBy(g => g.Name).Select(g => new { g.Id, g.Name, g.ExportFormats }).ToListAsync(HttpContext.RequestAborted);
            return new PermissionsList
            {
                Users = users.Select(u => new SubjectPermissions
                {
                    Id = u.Id.ToString(),
                    Name = u.UserName,
                    Permissions = ExportFormatNames.ToNames((ExportFormats)u.ExportFormats),
                    IsAdministrator = u.RoleId == DbModel.Role.AdministratorId,
                }).ToList(),
                Groups = groups.Select(g => new SubjectPermissions
                {
                    Id = g.Id.ToString(),
                    Name = g.Name,
                    Permissions = ExportFormatNames.ToNames((ExportFormats)g.ExportFormats),
                }).ToList(),
            };
        }

        [HttpPut("users/{id}")]
        public async Task<IActionResult> SetUser(Guid id, [FromBody] PermissionsInput input)
        {
            if (!ExportFormatNames.TryFromNames(input?.Permissions, out ExportFormats flags))
            {
                return BadRequest(new { errors = new[] { "Unknown permission. Allowed: " + string.Join(", ", ExportFormatNames.PermissionNames) } });
            }

            DbModel.AppUser user = await db.AppUsers.SingleOrDefaultAsync(u => u.Id == id, HttpContext.RequestAborted);
            if (user == null)
            {
                return NotFound();
            }

            user.ExportFormats = (int)flags;
            await db.SaveChangesAsync(HttpContext.RequestAborted);
            await audit.RecordAsync(new AuditEntry(AuditActions.ExportPermissionsChanged).Target(AuditTargets.User, user.Id, user.UserName)
                .With("permissions", ExportFormatNames.ToNames(flags)));
            return NoContent();
        }

        [HttpPut("groups/{id}")]
        public async Task<IActionResult> SetGroup(long id, [FromBody] PermissionsInput input)
        {
            if (!ExportFormatNames.TryFromNames(input?.Permissions, out ExportFormats flags))
            {
                return BadRequest(new { errors = new[] { "Unknown permission. Allowed: " + string.Join(", ", ExportFormatNames.PermissionNames) } });
            }

            DbModel.UserGroup group = await db.UserGroups.SingleOrDefaultAsync(g => g.Id == id, HttpContext.RequestAborted);
            if (group == null)
            {
                return NotFound();
            }

            group.ExportFormats = (int)flags;
            await db.SaveChangesAsync(HttpContext.RequestAborted);
            await audit.RecordAsync(new AuditEntry(AuditActions.ExportPermissionsChanged).Target(AuditTargets.UserGroup, group.Id, group.Name)
                .With("permissions", ExportFormatNames.ToNames(flags)));
            return NoContent();
        }
    }
}
