using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NSwag.Annotations;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-079: migracja wpisów przestarzałej listy <c>ServerOptions.Users</c> (SMTP AUTH, hasła jawnym tekstem w pliku)
    /// do kont w bazie. Wyłącznie Administrator w sesji przeglądarki. Hasła są tylko hashowane i nigdy zwracane.
    /// </summary>
    [Route("api/admin/legacy-users")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminLegacyUsersController : ControllerBase
    {
        private readonly FakeSmtpDbContext db;
        private readonly IOptionsMonitor<ServerOptions> serverOptions;
        private readonly IAppPasswordHasher passwordHasher;
        private readonly IAuditLog audit;

        public AdminLegacyUsersController(FakeSmtpDbContext db, IOptionsMonitor<ServerOptions> serverOptions,
            IAppPasswordHasher passwordHasher, IAuditLog audit = null)
        {
            this.db = db;
            this.serverOptions = serverOptions;
            this.passwordHasher = passwordHasher;
            this.audit = audit ?? NullAuditLog.Instance;
        }

        public sealed class LegacyUsersStatus
        {
            /// <summary>Entries of the list with a login that is not in the database yet and can be imported.</summary>
            public string[] Importable { get; set; }

            /// <summary>Entries whose login is already an account in the database (the list is ignored for them).</summary>
            public string[] AlreadyAccounts { get; set; }

            /// <summary>Entries without a password (they cannot be imported).</summary>
            public string[] WithoutPassword { get; set; }
        }

        public sealed class ImportResult
        {
            public string[] Imported { get; set; }

            public string[] Skipped { get; set; }
        }

        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(LegacyUsersStatus), Description = "")]
        public async Task<LegacyUsersStatus> Status()
        {
            Response.Headers["Cache-Control"] = "no-store";
            Classified c = await ClassifyAsync();
            return new LegacyUsersStatus
            {
                Importable = c.Importable.Select(u => u.Username).ToArray(),
                AlreadyAccounts = c.Existing.ToArray(),
                WithoutPassword = c.WithoutPassword.ToArray(),
            };
        }

        [HttpPost("import")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ImportResult), Description = "")]
        public async Task<ImportResult> Import()
        {
            Response.Headers["Cache-Control"] = "no-store";
            Classified c = await ClassifyAsync();
            var imported = new List<string>();
            foreach (UserOptions legacy in c.Importable)
            {
                var user = new AppUser
                {
                    UserName = legacy.Username.Trim(),
                    NormalizedUserName = AppUser.NormalizeUserName(legacy.Username),
                    RoleId = Role.UserId,
                    IsEnabled = true,
                    // Hasło zachowane, żeby dotychczasowe skrypty SMTP AUTH działały dalej; konto z wymuszoną zmianą hasła
                    // nie przechodzi SMTP AUTH.
                    MustChangePassword = false,
                    DefaultMailbox = string.IsNullOrWhiteSpace(legacy.DefaultMailbox)
                        || string.Equals(legacy.DefaultMailbox, "Default", StringComparison.OrdinalIgnoreCase) ? null : legacy.DefaultMailbox.Trim(),
                    CreatedAt = DateTime.UtcNow,
                };
                passwordHasher.SetPassword(user, legacy.Password);
                db.AppUsers.Add(user);
                imported.Add(user.UserName);
            }

            if (imported.Count > 0)
            {
                await db.SaveChangesAsync(HttpContext.RequestAborted);
                await audit.RecordAsync(new AuditEntry(AuditActions.UserLegacyImported).With("imported", imported.ToArray()));
            }

            return new ImportResult { Imported = imported.ToArray(), Skipped = c.Existing.Concat(c.WithoutPassword).ToArray() };
        }

        private sealed class Classified
        {
            public List<UserOptions> Importable { get; } = new();
            public List<string> Existing { get; } = new();
            public List<string> WithoutPassword { get; } = new();
        }

        private async Task<Classified> ClassifyAsync()
        {
            var result = new Classified();
            var seen = new HashSet<string>();
            foreach (UserOptions legacy in serverOptions.CurrentValue.Users ?? Array.Empty<UserOptions>())
            {
                string normalized = AppUser.NormalizeUserName(legacy?.Username);
                if (string.IsNullOrEmpty(normalized) || !seen.Add(normalized))
                {
                    continue;
                }

                if (await db.AppUsers.AsNoTracking().AnyAsync(u => u.NormalizedUserName == normalized, HttpContext.RequestAborted))
                {
                    result.Existing.Add(legacy.Username);
                }
                else if (string.IsNullOrEmpty(legacy.Password))
                {
                    result.WithoutPassword.Add(legacy.Username);
                }
                else
                {
                    result.Importable.Add(legacy);
                }
            }

            return result;
        }
    }
}
