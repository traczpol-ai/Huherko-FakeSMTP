using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;

namespace Huherko.FakeSmtp.Server.Identity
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

        public TimeSpan LockoutDuration { get; init; } = TimeSpan.FromMinutes(5);
    }

    /// <summary>
    /// RA-007: limit nieudanych logowań z jednego adresu IP (wszystkie konta i kanały razem), sprawdzany przed licznikiem konta.
    /// Atakujący z jednego adresu nie zablokuje cudzych kont, tylko własny adres na czas okna. Adresy loopback są pominięte
    /// (za reverse proxy na tym samym hoście wszyscy klienci mieliby jeden adres).
    /// </summary>
    public static class LoginIpThrottle
    {
        public const int MaxFailures = 20;

        public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Generic.Queue<DateTime>> Failures = new();

        private static bool Exempt(string ip) =>
            string.IsNullOrWhiteSpace(ip) || (System.Net.IPAddress.TryParse(ip, out var parsed) && System.Net.IPAddress.IsLoopback(parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed));

        public static bool IsBlocked(string ip, DateTime nowUtc)
        {
            if (Exempt(ip) || !Failures.TryGetValue(ip, out var queue))
            {
                return false;
            }

            lock (queue)
            {
                while (queue.Count > 0 && nowUtc - queue.Peek() > Window)
                {
                    queue.Dequeue();
                }

                return queue.Count >= MaxFailures;
            }
        }

        public static void RegisterFailure(string ip, DateTime nowUtc)
        {
            if (Exempt(ip))
            {
                return;
            }

            if (Failures.Count > 10000)
            {
                foreach (var key in Failures.Keys)
                {
                    if (Failures.TryGetValue(key, out var q) && !IsBlocked(key, nowUtc) && q.Count == 0)
                    {
                        Failures.TryRemove(key, out _);
                    }
                }
            }

            var queue = Failures.GetOrAdd(ip, _ => new System.Collections.Generic.Queue<DateTime>());
            lock (queue)
            {
                while (queue.Count > 0 && nowUtc - queue.Peek() > Window)
                {
                    queue.Dequeue();
                }

                queue.Enqueue(nowUtc);
            }
        }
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
        /// Jak wyżej, z adresem IP klienta do audit logu (etap 14). Dla Web adres bierze się z żądania HTTP,
        /// więc ten wariant jest dla IMAP i POP3.
        /// </summary>
        Task<LoginResult> CheckPasswordSignInAsync(string userName, string password, string channel, string sourceIp,
            CancellationToken cancellationToken = default);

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

        private readonly FakeSmtpDbContext dbContext;
        private readonly IAppPasswordHasher passwordHasher;
        private readonly IPasswordPolicy passwordPolicy;
        private readonly LoginLockoutOptions lockoutOptions;
        private readonly TimeProvider timeProvider;
        private readonly ILogger<AccountService> logger;
        private readonly IAuditLog audit;
        private readonly bool deviceBoundOnly;

        public AccountService(FakeSmtpDbContext dbContext, IAppPasswordHasher passwordHasher, IPasswordPolicy passwordPolicy,
            LoginLockoutOptions lockoutOptions = null, TimeProvider timeProvider = null, ILogger<AccountService> logger = null,
            IAuditLog audit = null, Microsoft.Extensions.Configuration.IConfiguration configuration = null)
        {
            deviceBoundOnly = PasskeyRelyingPartyResolver.DeviceBoundOnly(configuration);
            this.audit = audit ?? NullAuditLog.Instance;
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

        public Task<LoginResult> CheckPasswordSignInAsync(string userName, string password, string channel,
            CancellationToken cancellationToken = default) =>
            CheckPasswordSignInAsync(userName, password, channel, null, cancellationToken);

        public async Task<LoginResult> CheckPasswordSignInAsync(string userName, string password, string channel, string sourceIp,
            CancellationToken cancellationToken = default)
        {
            channel = string.IsNullOrWhiteSpace(channel) ? "Web" : channel;
            // Web: kanał i IP uzupełnia AuditLog z żądania HTTP; IMAP/POP3 podają je jawnie.
            string auditChannel = channel == "Web" ? null : channel;
            if (LoginIpThrottle.IsBlocked(sourceIp, UtcNow))
            {
                logger.LogWarning("{Channel} login refused: too many failed sign-ins from {SourceIp}", channel, sourceIp);
                await audit.RecordAsync(new AuditEntry(AuditActions.LoginRejectedLockedOut, AuditOutcome.Denied) { ActorUnknown = true }
                    .Source(auditChannel, sourceIp)
                    .With("reason", "ip_throttled"));
                return Fail(LoginOutcome.LockedOut);
            }

            string normalized = AppUser.NormalizeUserName(userName);
            AppUser user = string.IsNullOrEmpty(normalized) || string.IsNullOrEmpty(password)
                ? null
                : await dbContext.AppUsers.Include(u => u.Role)
                    .SingleOrDefaultAsync(u => u.NormalizedUserName == normalized, cancellationToken);

            if (user == null)
            {
                passwordHasher.VerifyPassword(TimingDummy.Value, password ?? string.Empty);
                LoginIpThrottle.RegisterFailure(sourceIp, UtcNow);
                logger.LogWarning("{Channel} login failed: unknown user", channel);
                // Wpisany login nie trafia do audytu: użytkownicy zdarza się wpisać tam hasło.
                await audit.RecordAsync(new AuditEntry(AuditActions.LoginFailed, AuditOutcome.Failure) { ActorUnknown = true }
                    .Source(auditChannel, sourceIp)
                    .With("reason", "unknown_user"));
                return Fail(LoginOutcome.InvalidCredentials);
            }

            DateTime now = UtcNow;
            if (user.LockoutEnd.HasValue && user.LockoutEnd.Value > now)
            {
                // W czasie blokady hasła nie sprawdzamy (brak wyroczni) i nie przedłużamy blokady.
                logger.LogWarning("{Channel} login refused: account {UserId} is locked out until {LockoutEnd:o}", channel, user.Id, user.LockoutEnd);
                await audit.RecordAsync(AttemptOn(AuditActions.LoginRejectedLockedOut, AuditOutcome.Denied, user, auditChannel, sourceIp)
                    .With("lockoutEnd", user.LockoutEnd));
                return Fail(LoginOutcome.LockedOut);
            }

            PasswordCheckResult check = passwordHasher.VerifyPassword(user, password);
            if (check == PasswordCheckResult.Failed || !user.IsEnabled)
            {
                bool lockedNow = false;
                if (check == PasswordCheckResult.Failed)
                {
                    LoginIpThrottle.RegisterFailure(sourceIp, now);
                    lockedNow = await RegisterFailureAsync(user, now, cancellationToken);
                }

                logger.LogWarning("{Channel} login failed for account {UserId} ({Reason})", channel, user.Id,
                    check == PasswordCheckResult.Failed ? "bad password" : "account disabled");
                await audit.RecordAsync(AttemptOn(AuditActions.LoginFailed, AuditOutcome.Failure, user, auditChannel, sourceIp)
                    .With("reason", check == PasswordCheckResult.Failed ? "bad_password" : "account_disabled"));
                if (lockedNow)
                {
                    await audit.RecordAsync(AttemptOn(AuditActions.AccountLockedOut, AuditOutcome.Success, user, auditChannel, sourceIp)
                        .With("lockoutEnd", user.LockoutEnd)
                        .With("maxFailedAttempts", lockoutOptions.MaxFailedAttempts));
                }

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
            user.GroupGrants = await UserGroupPermissions.LoadAsync(dbContext, user.Id, cancellationToken);
            await LoadPasskeyCountAsync(user, cancellationToken);

            logger.LogInformation("{Channel} login succeeded for account {UserId}", channel, user.Id);
            if (auditChannel != null && user.MustChangePassword)
            {
                // IMAP/POP3 nie logują konta z wymuszoną zmianą hasła (MailAuthenticator), więc to nie jest udane logowanie.
                await audit.RecordAsync(AttemptOn(AuditActions.LoginFailed, AuditOutcome.Denied, user, auditChannel, sourceIp)
                    .With("reason", "password_change_required"));
            }
            else
            {
                await audit.RecordAsync(new AuditEntry(AuditActions.LoginSucceeded)
                    .Actor(user.Id, user.UserName)
                    .Source(auditChannel, sourceIp)
                    .Target(AuditTargets.User, user.Id, user.UserName));
            }

            return new LoginResult { Outcome = LoginOutcome.Succeeded, User = user };
        }

        /// <summary>Próba dotycząca konta: aktor nieznany (hasło niepotwierdzone), cel = konto.</summary>
        private static AuditEntry AttemptOn(string action, AuditOutcome outcome, AppUser user, string channel, string sourceIp)
        {
            var entry = new AuditEntry(action, outcome).Source(channel, sourceIp).Target(AuditTargets.User, user.Id, user.UserName);
            entry.ActorUnknown = true;
            return entry;
        }

        /// <summary>Zwraca true, gdy ta porażka zablokowała konto.</summary>
        private async Task<bool> RegisterFailureAsync(AppUser user, DateTime now, CancellationToken cancellationToken)
        {
            bool lockedNow = false;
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
                lockedNow = true;
            }

            await dbContext.Entry(user).ReloadAsync(cancellationToken);
            return lockedNow;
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

            await UserGroupPermissions.ApplyAsync(dbContext, user, cancellationToken);
            await LoadPasskeyCountAsync(user, cancellationToken);
            return user;
        }

        /// <summary>ADR-076: liczba passkeys potrzebna tylko wtedy, gdy konto je wymaga (claim ograniczonej sesji).</summary>
        private async Task LoadPasskeyCountAsync(AppUser user, CancellationToken cancellationToken)
        {
            user.GlobalPasskeyRequired = await PasskeySettingsReader.IsGlobalRequiredAsync(dbContext, cancellationToken);
            if (user.PasskeyEnforced)
            {
                // Przy trybie „tylko device-bound” passkeys synchronizowane się nie liczą: użytkownik musi zarejestrować nowy.
                user.PasskeyCount = await dbContext.UserPasskeys.CountAsync(
                    k => k.UserId == user.Id && (!deviceBoundOnly || !k.IsBackupEligible), cancellationToken);
            }
        }

        public async Task<AppUser> FindUserForSessionAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            AppUser user = await dbContext.AppUsers.AsNoTracking().Include(u => u.Role)
                .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            if (user == null || !user.IsEnabled || string.IsNullOrEmpty(user.PasswordHash))
            {
                return null;
            }

            await UserGroupPermissions.ApplyAsync(dbContext, user, cancellationToken);
            await LoadPasskeyCountAsync(user, cancellationToken);
            return user;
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
                await audit.RecordAsync(SelfEntry(AuditActions.PasswordChangeFailed, AuditOutcome.Denied, user).With("reason", "locked_out"));
                return new ChangePasswordResult
                {
                    Outcome = ChangePasswordOutcome.WrongCurrentPassword,
                    Errors = new[] { "The account is temporarily locked after too many failed attempts. Try again later." },
                };
            }

            if (passwordHasher.VerifyPassword(user, currentPassword) == PasswordCheckResult.Failed)
            {
                // Błędne obecne hasło liczy się do blokady jak nieudane logowanie (ochrona przed zgadywaniem z przejętej sesji).
                bool lockedNow = await RegisterFailureAsync(user, UtcNow, cancellationToken);
                logger.LogWarning("Password change failed for account {UserId}: wrong current password", user.Id);
                await audit.RecordAsync(SelfEntry(AuditActions.PasswordChangeFailed, AuditOutcome.Failure, user)
                    .With("reason", "wrong_current_password"));
                if (lockedNow)
                {
                    await audit.RecordAsync(SelfEntry(AuditActions.AccountLockedOut, AuditOutcome.Success, user)
                        .With("lockoutEnd", user.LockoutEnd)
                        .With("maxFailedAttempts", lockoutOptions.MaxFailedAttempts));
                }

                return new ChangePasswordResult
                {
                    Outcome = ChangePasswordOutcome.WrongCurrentPassword,
                    Errors = new[] { "The current password is incorrect." },
                };
            }

            var errors = new List<string>();
            if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
            {
                errors.Add("The new password and its confirmation do not match.");
            }

            errors.AddRange(passwordPolicy.Validate(newPassword, user.UserName));

            if (errors.Count == 0 && string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
            {
                errors.Add("The new password must differ from the current one.");
            }

            if (errors.Count > 0)
            {
                // Komunikaty polityki haseł nie zawierają hasła, ale do audytu idzie tylko ich liczba.
                await audit.RecordAsync(SelfEntry(AuditActions.PasswordChangeFailed, AuditOutcome.Failure, user)
                    .With("reason", "invalid_new_password").With("errorCount", errors.Count));
                return new ChangePasswordResult { Outcome = ChangePasswordOutcome.Invalid, Errors = errors };
            }

            // SetPassword zmienia SecurityStamp: inne sesje tego użytkownika tracą ważność.
            passwordHasher.SetPassword(user, newPassword);
            user.MustChangePassword = false;
            user.FailedLoginCount = 0;
            user.LockoutEnd = null;
            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Password changed for account {UserId}", user.Id);
            await audit.RecordAsync(SelfEntry(AuditActions.PasswordChanged, AuditOutcome.Success, user)
                .With("sessionsRevoked", true));
            return new ChangePasswordResult { Outcome = ChangePasswordOutcome.Changed, User = user };
        }

        private static AuditEntry SelfEntry(string action, AuditOutcome outcome, AppUser user) =>
            new AuditEntry(action, outcome).Actor(user.Id, user.UserName).Target(AuditTargets.User, user.Id, user.UserName);

        private static LoginResult Fail(LoginOutcome outcome) => new() { Outcome = outcome };
    }
}
