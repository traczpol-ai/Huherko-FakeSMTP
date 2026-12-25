using System;
using System.Collections.Generic;
using System.Linq;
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

        /// <summary>
        /// ADR-097: creates the administrator with a random one-time password. The password is saved only in the file
        /// <see cref="IInitialAdminPasswordFile"/> and has to be changed at the first sign-in.
        /// </summary>
        Task<BootstrapResult> CreateFirstAdministratorWithGeneratedPasswordAsync(string login, string via,
            CancellationToken cancellationToken = default);
    }

    public class AdminBootstrapService : IAdminBootstrapService
    {
        /// <summary>Login of an administrator that is created without asking (ADR-067, ADR-097).</summary>
        public const string DefaultLogin = "admin";

        public const int MaxLoginLength = AdminLoginPolicy.MaxLoginLength;

        // Serializuje bootstrap w obrębie procesu; między procesami (CLI + działająca usługa)
        // chroni transakcja SQLite (Microsoft.Data.Sqlite zaczyna ją jako BEGIN IMMEDIATE).
        private static readonly SemaphoreSlim BootstrapLock = new(1, 1);

        private readonly FakeSmtpDbContext dbContext;
        private readonly IAppPasswordHasher passwordHasher;
        private readonly IPasswordPolicy passwordPolicy;
        private readonly IBootstrapTokenStore tokenStore;
        private readonly IAuditLog audit;
        private readonly IInitialAdminPasswordFile passwordFile;

        public AdminBootstrapService(FakeSmtpDbContext dbContext, IAppPasswordHasher passwordHasher,
            IPasswordPolicy passwordPolicy, IBootstrapTokenStore tokenStore = null, IAuditLog audit = null,
            IInitialAdminPasswordFile passwordFile = null)
        {
            this.passwordFile = passwordFile;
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

        /// <summary>Reguły loginu administratora; wspólne z instalatorem MSI (<see cref="AdminLoginPolicy"/>).</summary>
        public static IReadOnlyList<string> ValidateLogin(string login) => AdminLoginPolicy.Validate(login);

        public Task<BootstrapResult> CreateFirstAdministratorAsync(string login, string password,
            string confirmPassword, string via, CancellationToken cancellationToken = default) =>
            CreateAsync(login, password, confirmPassword, via, generated: false, cancellationToken);

        public Task<BootstrapResult> CreateFirstAdministratorWithGeneratedPasswordAsync(string login, string via,
            CancellationToken cancellationToken = default)
        {
            if (passwordFile == null)
            {
                throw new InvalidOperationException("A generated password needs a file to save it in.");
            }

            string password = InitialAdminPasswordFile.GeneratePassword(passwordPolicy, login);
            return CreateAsync(login, password, password, via, generated: true, cancellationToken);
        }

        private async Task<BootstrapResult> CreateAsync(string login, string password, string confirmPassword, string via,
            bool generated, CancellationToken cancellationToken)
        {
            var errors = new List<string>(ValidateLogin(login));
            if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            {
                errors.Add("The password and its confirmation do not match.");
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
                    MustChangePassword = generated,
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
                if (generated)
                {
                    // Before the commit: without the file nobody would know the password of the new account.
                    passwordFile.Write(password);
                }

                try
                {
                    await transaction.CommitAsync(cancellationToken);
                }
                catch when (generated)
                {
                    passwordFile.Delete();
                    throw;
                }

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
                .With("changeRequiredAtLogin", generated)
                .With("role", Role.AdministratorName));
            return new BootstrapResult { Outcome = BootstrapOutcome.Created };
        }

        private BootstrapResult Closed()
        {
            tokenStore?.Invalidate();
            return new BootstrapResult
            {
                Outcome = BootstrapOutcome.Closed,
                Errors = new[] { "Administrator bootstrap is closed: an administrator already exists." },
            };
        }
    }
}
