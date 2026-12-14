using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;

namespace Huherko.FakeSmtp.Server.Identity
{
    public enum AdminRecoveryOutcome
    {
        /// <summary>Istniejące konto stało się aktywnym administratorem z nowym hasłem.</summary>
        Recovered,

        /// <summary>Konta nie było: utworzono nowego administratora.</summary>
        Created,

        Invalid,
    }

    public sealed class AdminRecoveryResult
    {
        public AdminRecoveryOutcome Outcome { get; init; }

        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        /// <summary>Liczba unieważnionych sesji Web tego konta.</summary>
        public int RevokedSessions { get; init; }

        public bool Succeeded => Outcome != AdminRecoveryOutcome.Invalid;
    }

    /// <summary>
    /// O7 (ADR-039): odzyskanie dostępu, gdy nie ma żadnego działającego administratora (zapomniane hasło, konto
    /// wyłączone, zablokowane albo zdegradowane). Dostępne wyłącznie z wiersza poleceń na serwerze
    /// (<c>--reset-admin-password --admin-user &lt;login&gt;</c>, hasło ze stdin), nigdy przez Web ani API: kto może
    /// uruchomić program z dostępem do pliku bazy, i tak ma pełną kontrolę nad danymi.
    /// </summary>
    public interface IAdminRecoveryService
    {
        Task<AdminRecoveryResult> RecoverAsync(string login, string password, string confirmPassword,
            CancellationToken cancellationToken = default);
    }

    public class AdminRecoveryService : IAdminRecoveryService
    {
        private readonly FakeSmtpDbContext dbContext;
        private readonly IAppPasswordHasher passwordHasher;
        private readonly IPasswordPolicy passwordPolicy;
        private readonly IWebSessionService sessions;
        private readonly IAuditLog audit;
        private readonly TimeProvider clock;

        public AdminRecoveryService(FakeSmtpDbContext dbContext, IAppPasswordHasher passwordHasher, IPasswordPolicy passwordPolicy,
            IWebSessionService sessions, IAuditLog audit = null, TimeProvider clock = null)
        {
            this.dbContext = dbContext;
            this.passwordHasher = passwordHasher;
            this.passwordPolicy = passwordPolicy;
            this.sessions = sessions;
            this.audit = audit ?? NullAuditLog.Instance;
            this.clock = clock ?? TimeProvider.System;
        }

        public async Task<AdminRecoveryResult> RecoverAsync(string login, string password, string confirmPassword,
            CancellationToken cancellationToken = default)
        {
            var errors = new List<string>(AdminBootstrapService.ValidateLogin(login));
            if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            {
                errors.Add("The password and its confirmation do not match.");
            }

            errors.AddRange(passwordPolicy.Validate(password, login));
            if (errors.Count > 0)
            {
                return new AdminRecoveryResult { Outcome = AdminRecoveryOutcome.Invalid, Errors = errors };
            }

            string trimmed = login.Trim();
            string normalized = AppUser.NormalizeUserName(trimmed);
            DateTime now = clock.GetUtcNow().UtcDateTime;

            AppUser user = await dbContext.AppUsers.SingleOrDefaultAsync(u => u.NormalizedUserName == normalized, cancellationToken);
            bool created = user == null;
            string previousRole = null;
            bool wasDisabled = false, wasLockedOut = false;
            if (created)
            {
                user = new AppUser
                {
                    UserName = trimmed,
                    NormalizedUserName = normalized,
                    CreatedAt = now,
                };
                dbContext.AppUsers.Add(user);
            }
            else
            {
                previousRole = user.RoleId == Role.AdministratorId ? Role.AdministratorName : Role.UserName;
                wasDisabled = !user.IsEnabled;
                wasLockedOut = user.LockoutEnd.HasValue && user.LockoutEnd.Value > now;
                user.UpdatedAt = now;
            }

            user.RoleId = Role.AdministratorId;
            user.IsEnabled = true;
            user.MustChangePassword = false;
            user.FailedLoginCount = 0;
            user.LockoutEnd = null;
            user.CanMarkMessagesRead = true;
            user.CanDeleteMessages = true;
            // Nowe hasło i nowy SecurityStamp: stare cookie i sesje IMAP/POP3 tego konta tracą ważność.
            passwordHasher.SetPassword(user, password);
            await dbContext.SaveChangesAsync(cancellationToken);

            int revoked = created ? 0 : await sessions.RevokeAllAsync(user.Id, cancellationToken);

            var entry = new AuditEntry(AuditActions.UserAdminRecovered)
                .Actor(null, "cli")
                .Source(AuditChannels.Cli, null)
                .Target(AuditTargets.User, user.Id, user.UserName)
                .With("created", created)
                .With("role", Role.AdministratorName)
                .With("revokedSessions", revoked);
            if (!created)
            {
                entry.With("previousRole", previousRole).With("wasDisabled", wasDisabled).With("wasLockedOut", wasLockedOut);
            }

            await audit.RecordAsync(entry);
            return new AdminRecoveryResult
            {
                Outcome = created ? AdminRecoveryOutcome.Created : AdminRecoveryOutcome.Recovered,
                RevokedSessions = revoked,
            };
        }
    }
}
