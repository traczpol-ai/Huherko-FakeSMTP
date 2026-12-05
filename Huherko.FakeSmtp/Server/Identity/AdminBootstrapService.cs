using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;

namespace Huherko.FakeSmtp.Server.Identity
{
    public enum BootstrapOutcome
    {
        Created,

        /// <summary>Bootstrap jest już zamknięty (jest administrator albo flaga w <see cref="SystemState"/>).</summary>
        Closed,

        /// <summary>Dane wejściowe odrzucone (login, potwierdzenie, polityka haseł).</summary>
        Invalid,
    }

    public sealed class BootstrapResult
    {
        public BootstrapOutcome Outcome { get; init; }

        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        public bool Succeeded => Outcome == BootstrapOutcome.Created;
    }

    /// <summary>Tworzenie pierwszego administratora (ADR-004). Wspólne dla CLI i strony /setup.</summary>
    public interface IAdminBootstrapService
    {
        /// <summary>Bootstrap otwarty: brak flagi <see cref="SystemState.BootstrapCompleted"/> i brak administratora w bazie.</summary>
        Task<bool> IsBootstrapOpenAsync(CancellationToken cancellationToken = default);

        /// <summary>Tworzy administratora i trwale zamyka bootstrap. <c>via</c> ("cli"/"web") trafia do <see cref="SystemState"/>.</summary>
        Task<BootstrapResult> CreateFirstAdministratorAsync(string login, string password, string confirmPassword,
            string via, CancellationToken cancellationToken = default);
    }

    public class AdminBootstrapService : IAdminBootstrapService
    {
        public const int MaxLoginLength = 64;

        // Litery, cyfry oraz . _ - @ ; bez spacji i znaków sterujących.
        private static readonly Regex LoginPattern = new(@"^[\p{L}\p{N}._@-]+$", RegexOptions.CultureInvariant);

        // Serializuje bootstrap w obrębie procesu; między procesami (CLI + działająca usługa)
        // chroni transakcja SQLite (Microsoft.Data.Sqlite zaczyna ją jako BEGIN IMMEDIATE).
        private static readonly SemaphoreSlim BootstrapLock = new(1, 1);

        private readonly FakeSmtpDbContext dbContext;
        private readonly IAppPasswordHasher passwordHasher;
        private readonly IPasswordPolicy passwordPolicy;
        private readonly IBootstrapTokenStore tokenStore;
        private readonly IAuditLog audit;

        public AdminBootstrapService(FakeSmtpDbContext dbContext, IAppPasswordHasher passwordHasher,
            IPasswordPolicy passwordPolicy, IBootstrapTokenStore tokenStore = null, IAuditLog audit = null)
        {
            this.audit = audit ?? NullAuditLog.Instance;
            this.dbContext = dbContext;
            this.passwordHasher = passwordHasher;
            this.passwordPolicy = passwordPolicy;
            this.tokenStore = tokenStore;
        }

        public async Task<bool> IsBootstrapOpenAsync(CancellationToken cancellationToken = default)
        {
            bool completed = await dbContext.SystemState.AsNoTracking()
                .AnyAsync(s => s.Id == SystemState.SingletonId && s.BootstrapCompleted, cancellationToken);
            if (completed)
            {
                return false;
            }

            return !await dbContext.AppUsers.AsNoTracking()
                .AnyAsync(u => u.RoleId == Role.AdministratorId, cancellationToken);
        }

        public static IReadOnlyList<string> ValidateLogin(string login)
        {
            var errors = new List<string>();
            string trimmed = login?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                errors.Add("Login administratora jest wymagany.");
            }
            else
            {
                if (trimmed.Length > MaxLoginLength)
                {
                    errors.Add($"Login może mieć najwyżej {MaxLoginLength} znaków.");
                }

                if (!LoginPattern.IsMatch(trimmed))
                {
                    errors.Add("Login może zawierać tylko litery, cyfry oraz znaki . _ - @ (bez spacji).");
                }
            }

            return errors;
        }

        public async Task<BootstrapResult> CreateFirstAdministratorAsync(string login, string password,
            string confirmPassword, string via, CancellationToken cancellationToken = default)
        {
            var errors = new List<string>(ValidateLogin(login));
            if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            {
                errors.Add("Hasło i potwierdzenie hasła różnią się.");
            }

            errors.AddRange(passwordPolicy.Validate(password, login));

            if (errors.Count > 0)
            {
                // Zamknięty bootstrap ma pierwszeństwo przed błędami walidacji.
                if (!await IsBootstrapOpenAsync(cancellationToken))
                {
                    return Closed();
                }

                return new BootstrapResult { Outcome = BootstrapOutcome.Invalid, Errors = errors };
            }

            AppUser created;
            await BootstrapLock.WaitAsync(cancellationToken);
            try
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

                if (!await IsBootstrapOpenAsync(cancellationToken))
                {
                    return Closed();
                }

                string trimmedLogin = login.Trim();
                var admin = new AppUser
                {
                    UserName = trimmedLogin,
                    NormalizedUserName = AppUser.NormalizeUserName(trimmedLogin),
                    RoleId = Role.AdministratorId,
                    IsEnabled = true,
                    CanMarkMessagesRead = true,
                    CanDeleteMessages = true,
                };
                passwordHasher.SetPassword(admin, password);
                dbContext.AppUsers.Add(admin);

                var state = await dbContext.SystemState.SingleOrDefaultAsync(s => s.Id == SystemState.SingletonId, cancellationToken);
                if (state == null)
                {
                    state = new SystemState { Id = SystemState.SingletonId };
                    dbContext.SystemState.Add(state);
                }

                state.BootstrapCompleted = true;
                state.BootstrapCompletedAt = DateTime.UtcNow;
                state.BootstrapCompletedVia = via;

                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                created = admin;
            }
            finally
            {
                BootstrapLock.Release();
            }

            tokenStore?.Invalidate();
            await audit.RecordAsync(new AuditEntry(AuditActions.BootstrapAdminCreated)
                .Actor(created.Id, created.UserName)
                .Source(string.Equals(via, "cli", StringComparison.OrdinalIgnoreCase) ? AuditChannels.Cli : null, null)
                .Target(AuditTargets.User, created.Id, created.UserName)
                .With("via", via)
                .With("role", Role.AdministratorName));
            return new BootstrapResult { Outcome = BootstrapOutcome.Created };
        }

        private BootstrapResult Closed()
        {
            tokenStore?.Invalidate();
            return new BootstrapResult
            {
                Outcome = BootstrapOutcome.Closed,
                Errors = new[] { "Bootstrap administratora jest zamknięty: administrator już istnieje." },
            };
        }
    }
}
