using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;

namespace Rnwood.Smtp4dev.Server.Identity
{
    public enum LoginOutcome
    {
        Succeeded,

        /// <summary>Nieznany login, błędne hasło, konto wyłączone lub bez hasła.</summary>
        InvalidCredentials,

        /// <summary>Konto tymczasowo zablokowane po zbyt wielu nieudanych próbach.</summary>
        LockedOut,
    }

    public sealed class LoginResult
    {
        public LoginOutcome Outcome { get; init; }

        /// <summary>Użytkownik tylko przy <see cref="LoginOutcome.Succeeded"/>.</summary>
        public AppUser User { get; init; }

        public bool Succeeded => Outcome == LoginOutcome.Succeeded;
    }

    public enum ChangePasswordOutcome
    {
        Changed,
        WrongCurrentPassword,
        Invalid,
        UserNotFound,
    }

    public sealed class ChangePasswordResult
    {
        public ChangePasswordOutcome Outcome { get; init; }

        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        public AppUser User { get; init; }

        public bool Succeeded => Outcome == ChangePasswordOutcome.Changed;
    }

    /// <summary>Parametry blokady po nieudanych logowaniach (ADR-019).</summary>
    public sealed class LoginLockoutOptions
    {
        public int MaxFailedAttempts { get; init; } = 5;

        public TimeSpan LockoutDuration { get; init; } = TimeSpan.FromMinutes(15);
    }

    /// <summary>Logowanie hasłem, blokada po nieudanych próbach i zmiana własnego hasła (etap 3c).</summary>
    public interface IAccountService
    {
        Task<LoginResult> CheckPasswordSignInAsync(string userName, string password, CancellationToken cancellationToken = default);

        /// <summary>
        /// Jak wyżej, z nazwą kanału w logu (etap 8: „IMAP”). Blokada i licznik nieudanych prób są wspólne dla wszystkich kanałów.
        /// </summary>
        Task<LoginResult> CheckPasswordSignInAsync(string userName, string password, string channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// Zwraca aktywnego użytkownika, jeśli <paramref name="securityStamp"/> nadal się zgadza
        /// (zmiana hasła/uprawnień unieważnia sesje). W przeciwnym razie null.
        /// </summary>
        Task<AppUser> FindActiveUserAsync(Guid userId, string securityStamp, CancellationToken cancellationToken = default);

        /// <summary>Aktywny użytkownik z rolą do wystawienia nowego cookie (bez sprawdzania SecurityStamp). W przeciwnym razie null.</summary>
        Task<AppUser> FindUserForSessionAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<ChangePasswordResult> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword,
            string confirmPassword, CancellationToken cancellationToken = default);
    }

    public class AccountService : IAccountService
    {
        /// <summary>Hash wyliczony raz, weryfikowany dla nieznanego loginu, aby czas odpowiedzi nie zdradzał istnienia konta.</summary>
        private static readonly Lazy<AppUser> TimingDummy = new(() =>
        {
            var dummy = new AppUser { UserName = "dummy", NormalizedUserName = "DUMMY" };
            new AppPasswordHasher().SetPassword(dummy, Guid.NewGuid().ToString("N"));
            return dummy;
        });

        private readonly Smtp4devDbContext dbContext;
        private readonly IAppPasswordHasher passwordHasher;
        private readonly IPasswordPolicy passwordPolicy;
        private readonly LoginLockoutOptions lockoutOptions;
        private readonly TimeProvider timeProvider;
        private readonly ILogger<AccountService> logger;

        public AccountService(Smtp4devDbContext dbContext, IAppPasswordHasher passwordHasher, IPasswordPolicy passwordPolicy,
            LoginLockoutOptions lockoutOptions = null, TimeProvider timeProvider = null, ILogger<AccountService> logger = null)
        {
            this.dbContext = dbContext;
            this.passwordHasher = passwordHasher;
            this.passwordPolicy = passwordPolicy;
            this.lockoutOptions = lockoutOptions ?? new LoginLockoutOptions();
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AccountService>.Instance;
        }

        private DateTime UtcNow => timeProvider.GetUtcNow().UtcDateTime;

        public Task<LoginResult> CheckPasswordSignInAsync(string userName, string password,
            CancellationToken cancellationToken = default) =>
            CheckPasswordSignInAsync(userName, password, "Web", cancellationToken);

        public async Task<LoginResult> CheckPasswordSignInAsync(string userName, string password, string channel,
            CancellationToken cancellationToken = default)
        {
            channel = string.IsNullOrWhiteSpace(channel) ? "Web" : channel;
            string normalized = AppUser.NormalizeUserName(userName);
            AppUser user = string.IsNullOrEmpty(normalized) || string.IsNullOrEmpty(password)
                ? null
                : await dbContext.AppUsers.Include(u => u.Role)
                    .SingleOrDefaultAsync(u => u.NormalizedUserName == normalized, cancellationToken);

            if (user == null)
            {
                passwordHasher.VerifyPassword(TimingDummy.Value, password ?? string.Empty);
                logger.LogWarning("{Channel} login failed: unknown user", channel);
                return Fail(LoginOutcome.InvalidCredentials);
            }

            DateTime now = UtcNow;
            if (user.LockoutEnd.HasValue && user.LockoutEnd.Value > now)
            {
                // W czasie blokady hasła nie sprawdzamy (brak wyroczni) i nie przedłużamy blokady.
                logger.LogWarning("{Channel} login refused: account {UserId} is locked out until {LockoutEnd:o}", channel, user.Id, user.LockoutEnd);
                return Fail(LoginOutcome.LockedOut);
            }

            PasswordCheckResult check = passwordHasher.VerifyPassword(user, password);
            if (check == PasswordCheckResult.Failed || !user.IsEnabled)
            {
                if (check == PasswordCheckResult.Failed)
                {
                    await RegisterFailureAsync(user, now, cancellationToken);
                }

                logger.LogWarning("{Channel} login failed for account {UserId} ({Reason})", channel, user.Id,
                    check == PasswordCheckResult.Failed ? "bad password" : "account disabled");
                return Fail(LoginOutcome.InvalidCredentials);
            }

            if (check == PasswordCheckResult.SuccessRehashed)
            {
                // Rehash nie zmienia hasła, więc nie zmieniamy SecurityStamp (sesje zostają ważne).
                string stamp = user.SecurityStamp;
                passwordHasher.SetPassword(user, password);
                user.SecurityStamp = stamp;
            }

            user.FailedLoginCount = 0;
            user.LockoutEnd = null;
            user.LastLoginAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation("{Channel} login succeeded for account {UserId}", channel, user.Id);
            return new LoginResult { Outcome = LoginOutcome.Succeeded, User = user };
        }

        private async Task RegisterFailureAsync(AppUser user, DateTime now, CancellationToken cancellationToken)
        {
            // Atomowy przyrost w SQL, aby równoległe próby nie gubiły licznika.
            await dbContext.AppUsers.Where(u => u.Id == user.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLoginCount, u => u.FailedLoginCount + 1), cancellationToken);

            int failures = await dbContext.AppUsers.AsNoTracking().Where(u => u.Id == user.Id)
                .Select(u => u.FailedLoginCount).SingleAsync(cancellationToken);

            if (failures >= lockoutOptions.MaxFailedAttempts)
            {
                DateTime lockoutEnd = now.Add(lockoutOptions.LockoutDuration);
                await dbContext.AppUsers.Where(u => u.Id == user.Id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(u => u.LockoutEnd, lockoutEnd)
                        .SetProperty(u => u.FailedLoginCount, 0), cancellationToken);
                logger.LogWarning("Account {UserId} locked out until {LockoutEnd:o} after {Failures} failed logins",
                    user.Id, lockoutEnd, failures);
            }

            await dbContext.Entry(user).ReloadAsync(cancellationToken);
        }

        public async Task<AppUser> FindActiveUserAsync(Guid userId, string securityStamp,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(securityStamp))
            {
                return null;
            }

            AppUser user = await dbContext.AppUsers.AsNoTracking().Include(u => u.Role)
                .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);

            if (user == null || !user.IsEnabled || string.IsNullOrEmpty(user.PasswordHash)
                || !string.Equals(user.SecurityStamp, securityStamp, StringComparison.Ordinal))
            {
                return null;
            }

            return user;
        }

        public async Task<AppUser> FindUserForSessionAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            AppUser user = await dbContext.AppUsers.AsNoTracking().Include(u => u.Role)
                .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            return user == null || !user.IsEnabled || string.IsNullOrEmpty(user.PasswordHash) ? null : user;
        }

        public async Task<ChangePasswordResult> ChangePasswordAsync(Guid userId, string currentPassword,
            string newPassword, string confirmPassword, CancellationToken cancellationToken = default)
        {
            AppUser user = await dbContext.AppUsers.Include(u => u.Role)
                .SingleOrDefaultAsync(u => u.Id == userId && u.IsEnabled, cancellationToken);
            if (user == null)
            {
                return new ChangePasswordResult { Outcome = ChangePasswordOutcome.UserNotFound };
            }

            if (user.LockoutEnd.HasValue && user.LockoutEnd.Value > UtcNow)
            {
                return new ChangePasswordResult
                {
                    Outcome = ChangePasswordOutcome.WrongCurrentPassword,
                    Errors = new[] { "Konto jest tymczasowo zablokowane po zbyt wielu nieudanych próbach. Spróbuj później." },
                };
            }

            if (passwordHasher.VerifyPassword(user, currentPassword) == PasswordCheckResult.Failed)
            {
                // Błędne obecne hasło liczy się do blokady jak nieudane logowanie (ochrona przed zgadywaniem z przejętej sesji).
                await RegisterFailureAsync(user, UtcNow, cancellationToken);
                logger.LogWarning("Password change failed for account {UserId}: wrong current password", user.Id);
                return new ChangePasswordResult
                {
                    Outcome = ChangePasswordOutcome.WrongCurrentPassword,
                    Errors = new[] { "Obecne hasło jest nieprawidłowe." },
                };
            }

            var errors = new List<string>();
            if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
            {
                errors.Add("Nowe hasło i potwierdzenie różnią się.");
            }

            errors.AddRange(passwordPolicy.Validate(newPassword, user.UserName));

            if (errors.Count == 0 && string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
            {
                errors.Add("Nowe hasło musi różnić się od obecnego.");
            }

            if (errors.Count > 0)
            {
                return new ChangePasswordResult { Outcome = ChangePasswordOutcome.Invalid, Errors = errors };
            }

            // SetPassword zmienia SecurityStamp: inne sesje tego użytkownika tracą ważność.
            passwordHasher.SetPassword(user, newPassword);
            user.MustChangePassword = false;
            user.FailedLoginCount = 0;
            user.LockoutEnd = null;
            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Password changed for account {UserId}", user.Id);
            return new ChangePasswordResult { Outcome = ChangePasswordOutcome.Changed, User = user };
        }

        private static LoginResult Fail(LoginOutcome outcome) => new() { Outcome = outcome };
    }
}
