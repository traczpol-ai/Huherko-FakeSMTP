using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;

namespace Huherko.FakeSmtp.Server.Identity
{
    public enum UserAdminOutcome
    {
        Succeeded,
        NotFound,

        /// <summary>Błąd walidacji danych wejściowych (400).</summary>
        Invalid,

        /// <summary>Login zajęty (409).</summary>
        DuplicateUserName,

        /// <summary>Operacja odebrałaby dostęp ostatniemu aktywnemu administratorowi albo administratorowi samemu sobie (409).</summary>
        Forbidden,
    }

    public sealed class UserAdminResult
    {
        public UserAdminOutcome Outcome { get; init; }

        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        public AdminUserView User { get; init; }

        /// <summary>Zmienił się SecurityStamp (sesje użytkownika unieważnione).</summary>
        public bool SessionsRevoked { get; init; }

        public bool Succeeded => Outcome == UserAdminOutcome.Succeeded;
    }

    /// <summary>Widok użytkownika dla administratora. Nigdy nie zawiera hasha hasła ani SecurityStamp.</summary>
    public static class AuthMethods
    {
        public const string Local = "Local";
        public const string Entra = "Entra";
    }

    public sealed class AdminUserView
    {
        public Guid Id { get; init; }
        public string UserName { get; init; }
        public string DisplayName { get; init; }
        public string Role { get; init; }
        public bool IsEnabled { get; init; }
        public bool MustChangePassword { get; init; }
        public bool CanMarkMessagesRead { get; init; }
        public bool CanDeleteMessages { get; init; }
        public bool CanViewAllRecipients { get; init; }

        /// <summary>default mailbox of the account for mail sent with SMTP AUTH (null = Default).</summary>
        public string DefaultMailbox { get; init; }
        public bool IsLockedOut { get; init; }
        public DateTime? LockoutEnd { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime? UpdatedAt { get; init; }
        public DateTime? LastLoginAt { get; init; }

        /// <summary>"Local" or "Entra" (account without a password, linked with Entra ID)</summary>
        public string AuthMethod { get; init; } = AuthMethods.Local;

        /// <summary>
        /// UPN/e-mail that waits for the first sign-in or is matched to the Entra account; null for local accounts.
        /// </summary>
        public string EntraUpn { get; init; }

        /// <summary>Tenant ID (GUID) of the Entra account; null for local accounts.</summary>
        public string EntraTenantId { get; init; }

        /// <summary>Whether the Entra link already has a permanent object id (after the first sign-in).</summary>
        public bool EntraLinked { get; init; }

        /// <summary>Number of enabled access rules in enabled groups; without meaning for an administrator.</summary>
        public int AccessRuleCount { get; init; }

        /// <summary>
        /// the administrator requires a passkey for this account (only local accounts with the role User).
        /// </summary>
        public bool PasskeyRequired { get; init; }

        /// <summary>number of registered passkeys.</summary>
        public int PasskeyCount { get; init; }

        /// <summary>the requirement comes from the global setting (not from the flag of the account).</summary>
        public bool PasskeyRequiredGlobally { get; init; }
    }

    public sealed class CreateUserCommand
    {
        public string UserName { get; init; }
        public string DisplayName { get; init; }
        public string Role { get; init; }
        public string Password { get; init; }
        public string ConfirmPassword { get; init; }
        public bool CanMarkMessagesRead { get; init; }
        public bool CanDeleteMessages { get; init; }
        public bool CanViewAllRecipients { get; init; }

        /// <summary>ADR-079: domyślna skrzynka konta (null/puste = Default).</summary>
        public string DefaultMailbox { get; init; }

        /// <summary>
        /// "Local" (domyślnie): hasło tymczasowe, logowanie hasłem. "Entra": konto bez hasła, wiązane z Entra ID po e-mailu/UPN
        /// przy pierwszym logowaniu (ADR-067).
        /// </summary>
        public string AuthMethod { get; init; }

        /// <summary>Dla "Entra": UPN/e-mail z Entra ID; gdy pusty, używany jest login (musi wtedy być adresem e-mail).</summary>
        public string EntraUpn { get; init; }

        /// <summary>Dla "Entra": Tenant ID (GUID) skonfigurowanego dzierżawcy; pusty = jedyny skonfigurowany (ADR-072).</summary>
        public string EntraTenantId { get; init; }
    }

    /// <summary>Zmiana pól użytkownika; null = bez zmian.</summary>
    public sealed class UpdateUserCommand
    {
        /// <summary>Nowy login (null = bez zmiany). Zapisywany w bazie; stary login przestaje działać od razu.</summary>
        public string UserName { get; init; }
        public string DisplayName { get; init; }
        public string Role { get; init; }
        public bool? IsEnabled { get; init; }
        public bool? MustChangePassword { get; init; }
        public bool? CanMarkMessagesRead { get; init; }
        public bool? CanDeleteMessages { get; init; }
        public bool? CanViewAllRecipients { get; init; }

        /// <summary>ADR-079: domyślna skrzynka; null = bez zmiany, pusty ciąg = Default.</summary>
        public string DefaultMailbox { get; init; }

        /// <summary>ADR-076: wymaganie passkey (tylko konta lokalne z rolą User).</summary>
        public bool? PasskeyRequired { get; init; }
    }

    /// <summary>
    /// Zarządzanie kontami przez administratora (etap 4, ADR-020): tworzenie z hasłem tymczasowym,
    /// edycja roli i uprawnień, włączanie/wyłączanie, reset hasła z wymuszoną zmianą, odblokowanie,
    /// usuwanie. Hasła nigdy nie są zwracane ani logowane. Każda zmiana roli, stanu konta, uprawnień
    /// lub hasła zmienia SecurityStamp, więc istniejące sesje użytkownika tracą ważność.
    /// </summary>
    public interface IUserAdministrationService
    {
        Task<IReadOnlyList<AdminUserView>> ListAsync(CancellationToken cancellationToken = default);

        Task<AdminUserView> GetAsync(Guid id, CancellationToken cancellationToken = default);

        Task<UserAdminResult> CreateAsync(Guid actorId, CreateUserCommand command, CancellationToken cancellationToken = default);

        Task<UserAdminResult> UpdateAsync(Guid actorId, Guid id, UpdateUserCommand command, CancellationToken cancellationToken = default);

        Task<UserAdminResult> ResetPasswordAsync(Guid actorId, Guid id, string newPassword, string confirmPassword,
            CancellationToken cancellationToken = default);

        Task<UserAdminResult> UnlockAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default);

        Task<UserAdminResult> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default);
    }

    public class UserAdministrationService : IUserAdministrationService
    {
        public const int MaxUserNameLength = 64;
        public const int MaxDisplayNameLength = 128;

        public const string LastAdminError =
            "Operation not allowed: at least one active administrator must remain in the system.";

        public const string SelfError =
            "Operation not allowed: you cannot remove your own administrator role, disable or delete your own account.";

        private static readonly Regex UserNamePattern = new("^[A-Za-z0-9][A-Za-z0-9._@-]*$", RegexOptions.Compiled);

        /// <summary>
        /// Zmiany kont administratorów są serializowane w procesie, aby dwie równoległe operacje
        /// (np. wyłączenie dwóch ostatnich administratorów) nie przeszły obie sprawdzenia.
        /// SQLite i tak serializuje zapisy; semafor zamyka okno między odczytem a zapisem.
        /// </summary>
        private static readonly SemaphoreSlim AdminChangeLock = new(1, 1);

        private readonly FakeSmtpDbContext dbContext;
        private readonly IAppPasswordHasher passwordHasher;
        private readonly IPasswordPolicy passwordPolicy;
        private readonly TimeProvider timeProvider;
        private readonly ILogger<UserAdministrationService> logger;
        private readonly IAuditLog audit;

        public UserAdministrationService(FakeSmtpDbContext dbContext, IAppPasswordHasher passwordHasher,
            IPasswordPolicy passwordPolicy, TimeProvider timeProvider = null, ILogger<UserAdministrationService> logger = null,
            IAuditLog audit = null)
        {
            this.audit = audit ?? NullAuditLog.Instance;
            this.dbContext = dbContext;
            this.passwordHasher = passwordHasher;
            this.passwordPolicy = passwordPolicy;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<UserAdministrationService>.Instance;
        }

        private DateTime UtcNow => timeProvider.GetUtcNow().UtcDateTime;

        public async Task<IReadOnlyList<AdminUserView>> ListAsync(CancellationToken cancellationToken = default)
        {
            List<AppUser> users = await dbContext.AppUsers.AsNoTracking().Include(u => u.Role)
                .OrderBy(u => u.NormalizedUserName).ToListAsync(cancellationToken);
            DateTime now = UtcNow;
            Dictionary<Guid, int> ruleCounts = await dbContext.AccessRules.AsNoTracking()
                .Where(r => r.IsEnabled && r.Group.IsEnabled && r.Group.UserId != null)
                .GroupBy(r => r.Group.UserId.Value)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.UserId, x => x.Count, cancellationToken);

            // ADR-056: reguły włączonych grup użytkowników liczą się każdemu członkowi.
            var groupRuleCounts = await dbContext.AccessRules.AsNoTracking()
                .Where(r => r.IsEnabled && r.Group.IsEnabled && r.Group.UserGroupId != null && r.Group.UserGroup.IsEnabled)
                .GroupBy(r => r.Group.UserGroupId.Value)
                .Select(g => new { GroupId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.GroupId, x => x.Count, cancellationToken);
            if (groupRuleCounts.Count > 0)
            {
                var memberships = await dbContext.UserGroupMembers.AsNoTracking()
                    .Select(m => new { m.UserId, m.GroupId }).ToListAsync(cancellationToken);
                foreach (var m in memberships)
                {
                    if (groupRuleCounts.TryGetValue(m.GroupId, out int count))
                    {
                        ruleCounts[m.UserId] = ruleCounts.GetValueOrDefault(m.UserId) + count;
                    }
                }
            }

            Dictionary<Guid, UserExternalIdentity> links = await dbContext.UserExternalIdentities.AsNoTracking()
                .ToDictionaryAsync(i => i.UserId, cancellationToken);
            Dictionary<Guid, int> passkeyCounts = await dbContext.UserPasskeys.AsNoTracking()
                .GroupBy(k => k.UserId).Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.UserId, x => x.Count, cancellationToken);
            bool globalPasskey = await PasskeySettingsReader.IsGlobalRequiredAsync(dbContext, cancellationToken);
            return users.Select(u => ToView(u, now, ruleCounts.GetValueOrDefault(u.Id), links.GetValueOrDefault(u.Id),
                passkeyCounts.GetValueOrDefault(u.Id), globalPasskey)).ToList();
        }

        public async Task<AdminUserView> GetAsync(Guid id, CancellationToken cancellationToken = default)
        {
            AppUser user = await dbContext.AppUsers.AsNoTracking().Include(u => u.Role)
                .SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
            if (user == null)
            {
                return null;
            }

            int ruleCount = await dbContext.AccessRules.AsNoTracking()
                .CountAsync(r => r.IsEnabled && r.Group.IsEnabled && (r.Group.UserId == id
                    || (r.Group.UserGroupId != null && r.Group.UserGroup.IsEnabled
                        && dbContext.UserGroupMembers.Any(m => m.UserId == id && m.GroupId == r.Group.UserGroupId))), cancellationToken);
            UserExternalIdentity link = await dbContext.UserExternalIdentities.AsNoTracking()
                .SingleOrDefaultAsync(i => i.UserId == id, cancellationToken);
            int passkeyCount = await dbContext.UserPasskeys.AsNoTracking().CountAsync(k => k.UserId == id, cancellationToken);
            return ToView(user, UtcNow, ruleCount, link, passkeyCount, await PasskeySettingsReader.IsGlobalRequiredAsync(dbContext, cancellationToken));
        }

        public async Task<UserAdminResult> CreateAsync(Guid actorId, CreateUserCommand command,
            CancellationToken cancellationToken = default)
        {
            if (command == null)
            {
                return Invalid("No user data.");
            }

            var errors = new List<string>();
            string userName = command.UserName?.Trim();
            ValidateUserName(userName, errors);
            string displayName = NormalizeDisplayName(command.DisplayName, errors);
            int? roleId = ParseRole(command.Role ?? Role.UserName, errors);

            bool entra = string.Equals(command.AuthMethod?.Trim(), AuthMethods.Entra, StringComparison.OrdinalIgnoreCase);
            if (!entra && !string.IsNullOrWhiteSpace(command.AuthMethod)
                && !string.Equals(command.AuthMethod.Trim(), AuthMethods.Local, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("Unknown authentication method. Allowed: Local, Entra.");
            }

            string entraTenant = null;
            string entraUpn = null;
            if (entra)
            {
                // ADR-067: konto Entra nie ma hasła; zapisujemy oczekujące powiązanie, dopasowywane po UPN/e-mailu przy pierwszym logowaniu.
                entraUpn = NormalizeEntraUpn(string.IsNullOrWhiteSpace(command.EntraUpn) ? userName : command.EntraUpn, errors);
                // ADR-072: konto wskazuje dzierżawcę; bez wskazania działa tylko, gdy skonfigurowano dokładnie jednego.
                List<string> tenants = await dbContext.EntraTenants.AsNoTracking().OrderBy(t => t.CreatedAt).Select(t => t.TenantId).ToListAsync(cancellationToken);
                string wanted = command.EntraTenantId?.Trim();
                if (tenants.Count == 0)
                {
                    errors.Add("Add an Entra ID tenant in the Entra ID settings before creating Entra accounts.");
                }
                else if (string.IsNullOrEmpty(wanted))
                {
                    if (tenants.Count == 1)
                    {
                        entraTenant = tenants[0];
                    }
                    else
                    {
                        errors.Add("Choose the Entra ID tenant of this account.");
                    }
                }
                else
                {
                    entraTenant = tenants.FirstOrDefault(t => string.Equals(t, wanted, StringComparison.OrdinalIgnoreCase));
                    if (entraTenant == null)
                    {
                        errors.Add("The selected Entra ID tenant is not configured.");
                    }
                }

                if (!string.IsNullOrEmpty(entraTenant) && entraUpn != null && await dbContext.UserExternalIdentities.AnyAsync(
                    i => i.TenantId == entraTenant && i.ExpectedUpn == entraUpn, cancellationToken))
                {
                    errors.Add("This Entra e-mail/UPN is already linked to another account.");
                }
            }
            else
            {
                ValidateNewPassword(command.Password, command.ConfirmPassword, userName ?? string.Empty, errors);
            }

            if (errors.Count > 0)
            {
                return new UserAdminResult { Outcome = UserAdminOutcome.Invalid, Errors = errors };
            }

            string normalized = AppUser.NormalizeUserName(userName);
            if (await dbContext.AppUsers.AnyAsync(u => u.NormalizedUserName == normalized, cancellationToken))
            {
                return Duplicate();
            }

            var user = new AppUser
            {
                UserName = userName,
                NormalizedUserName = normalized,
                DisplayName = displayName,
                RoleId = roleId!.Value,
                IsEnabled = true,
                MustChangePassword = !entra,
                CanMarkMessagesRead = command.CanMarkMessagesRead,
                CanDeleteMessages = command.CanDeleteMessages,
                CanViewAllRecipients = command.CanViewAllRecipients,
                DefaultMailbox = string.IsNullOrWhiteSpace(command.DefaultMailbox) ? null : command.DefaultMailbox.Trim(),
                CreatedAt = UtcNow,
            };
            dbContext.AppUsers.Add(user);
            if (entra)
            {
                dbContext.UserExternalIdentities.Add(new UserExternalIdentity
                {
                    UserId = user.Id,
                    TenantId = entraTenant,
                    ExpectedUpn = entraUpn,
                    CreatedAt = UtcNow,
                });
            }
            else
            {
                passwordHasher.SetPassword(user, command.Password);
            }

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Wyścig z równoległym utworzeniem tego samego loginu (unikalny indeks).
                dbContext.Entry(user).State = EntityState.Detached;
                return Duplicate();
            }

            logger.LogInformation("Admin {ActorId} created account {UserId} with role {Role}", actorId, user.Id,
                RoleName(user.RoleId));
            await audit.RecordAsync(Entry(AuditActions.UserCreated, actorId, user)
                .With("role", RoleName(user.RoleId))
                .With("displayName", user.DisplayName)
                .With("isEnabled", user.IsEnabled)
                .With("changeRequiredAtLogin", user.MustChangePassword)
                .With("authMethod", entra ? AuthMethods.Entra : AuthMethods.Local)
                .With("canMarkMessagesRead", user.CanMarkMessagesRead)
                .With("canDeleteMessages", user.CanDeleteMessages)
                .With("canViewAllRecipients", user.CanViewAllRecipients));
            return Success(await GetAsync(user.Id, cancellationToken));
        }

        public async Task<UserAdminResult> UpdateAsync(Guid actorId, Guid id, UpdateUserCommand command,
            CancellationToken cancellationToken = default)
        {
            if (command == null)
            {
                return Invalid("There is nothing to change.");
            }

            var errors = new List<string>();
            int? newRoleId = command.Role == null ? null : ParseRole(command.Role, errors);
            string displayName = command.DisplayName == null ? null : NormalizeDisplayName(command.DisplayName, errors);
            string newUserName = command.UserName?.Trim();
            if (command.UserName != null)
            {
                ValidateUserName(newUserName, errors);
            }

            if (errors.Count > 0)
            {
                return new UserAdminResult { Outcome = UserAdminOutcome.Invalid, Errors = errors };
            }

            await AdminChangeLock.WaitAsync(cancellationToken);
            try
            {
                AppUser user = await dbContext.AppUsers.SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
                if (user == null)
                {
                    return NotFound();
                }

                int targetRole = newRoleId ?? user.RoleId;
                bool targetEnabled = command.IsEnabled ?? user.IsEnabled;

                bool losesAdminAccess = user.IsAdministrator && user.IsEnabled
                    && (targetRole != Role.AdministratorId || !targetEnabled);
                if (losesAdminAccess)
                {
                    if (user.Id == actorId)
                    {
                        await audit.RecordAsync(Entry(AuditActions.UserUpdated, actorId, user, AuditOutcome.Denied).With("reason", "self_admin_removal"));
                        return Forbidden(SelfError);
                    }

                    if (!await OtherActiveAdministratorExistsAsync(user.Id, cancellationToken))
                    {
                        await audit.RecordAsync(Entry(AuditActions.UserUpdated, actorId, user, AuditOutcome.Denied).With("reason", "last_administrator"));
                        return Forbidden(LastAdminError);
                    }
                }

                var changed = new List<string>();
                bool securityRelevant = false;

                string previousUserName = user.UserName;
                if (command.UserName != null && !string.Equals(user.UserName, newUserName, StringComparison.Ordinal))
                {
                    string normalizedNew = AppUser.NormalizeUserName(newUserName);
                    if (normalizedNew != user.NormalizedUserName
                        && await dbContext.AppUsers.AnyAsync(u => u.NormalizedUserName == normalizedNew && u.Id != user.Id, cancellationToken))
                    {
                        return new UserAdminResult { Outcome = UserAdminOutcome.DuplicateUserName, Errors = new[] { "A user with this login already exists." } };
                    }

                    // Uprawnienia (rola, flagi, reguły) są związane z identyfikatorem konta, nie z loginem, więc zmiana nie odbiera niczego.
                    user.UserName = newUserName;
                    user.NormalizedUserName = normalizedNew;
                    changed.Add(nameof(AppUser.UserName));
                    securityRelevant = true;
                }

                if (command.DisplayName != null && !string.Equals(user.DisplayName, displayName, StringComparison.Ordinal))
                {
                    user.DisplayName = displayName;
                    changed.Add(nameof(AppUser.DisplayName));
                }

                if (targetRole != user.RoleId)
                {
                    user.RoleId = targetRole;
                    changed.Add(nameof(AppUser.RoleId));
                    securityRelevant = true;
                }

                if (targetEnabled != user.IsEnabled)
                {
                    user.IsEnabled = targetEnabled;
                    changed.Add(nameof(AppUser.IsEnabled));
                    securityRelevant = true;
                }

                if (command.MustChangePassword.HasValue && command.MustChangePassword.Value != user.MustChangePassword)
                {
                    if (user.Id == actorId && command.MustChangePassword.Value)
                    {
                        return Invalid("Change your own password in the “Change password” menu.");
                    }

                    user.MustChangePassword = command.MustChangePassword.Value;
                    changed.Add(nameof(AppUser.MustChangePassword));
                    securityRelevant = true;
                }

                if (command.CanMarkMessagesRead.HasValue && command.CanMarkMessagesRead.Value != user.CanMarkMessagesRead)
                {
                    user.CanMarkMessagesRead = command.CanMarkMessagesRead.Value;
                    changed.Add(nameof(AppUser.CanMarkMessagesRead));
                    securityRelevant = true;
                }

                if (command.CanDeleteMessages.HasValue && command.CanDeleteMessages.Value != user.CanDeleteMessages)
                {
                    user.CanDeleteMessages = command.CanDeleteMessages.Value;
                    changed.Add(nameof(AppUser.CanDeleteMessages));
                    securityRelevant = true;
                }

                if (command.CanViewAllRecipients.HasValue && command.CanViewAllRecipients.Value != user.CanViewAllRecipients)
                {
                    // O1 (ADR-037): widoczność wszystkich odbiorców koperty, w tym BCC. Domyślnie wyłączone.
                    user.CanViewAllRecipients = command.CanViewAllRecipients.Value;
                    changed.Add(nameof(AppUser.CanViewAllRecipients));
                    securityRelevant = true;
                }

                if (command.DefaultMailbox != null)
                {
                    // ADR-079: nie wpływa na uprawnienia, więc nie unieważnia sesji.
                    string newMailbox = string.IsNullOrWhiteSpace(command.DefaultMailbox) ? null : command.DefaultMailbox.Trim();
                    if (newMailbox != user.DefaultMailbox)
                    {
                        user.DefaultMailbox = newMailbox;
                        changed.Add(nameof(AppUser.DefaultMailbox));
                    }
                }

                if (command.PasskeyRequired.HasValue && command.PasskeyRequired.Value != user.PasskeyRequired)
                {
                    // ADR-076: wymaganie dotyczy tylko kont lokalnych z rolą User; administrator nigdy nie jest do niego zmuszany.
                    if (command.PasskeyRequired.Value && (targetRole == Role.AdministratorId || string.IsNullOrEmpty(user.PasswordHash)))
                    {
                        return Invalid("The passkey requirement applies only to local accounts with the User role (not to administrators or Microsoft sign-in accounts).");
                    }

                    user.PasskeyRequired = command.PasskeyRequired.Value;
                    changed.Add(nameof(AppUser.PasskeyRequired));
                    // Nowy SecurityStamp kończy otwarte sesje, więc wymaganie działa od najbliższego logowania.
                    securityRelevant = true;
                }

                if (changed.Count == 0)
                {
                    return Success(await GetAsync(id, cancellationToken));
                }

                if (securityRelevant)
                {
                    user.SecurityStamp = AppUser.NewSecurityStamp();
                }

                user.UpdatedAt = UtcNow;
                await dbContext.SaveChangesAsync(cancellationToken);

                logger.LogInformation("Admin {ActorId} updated account {UserId}: {ChangedFields}", actorId, user.Id,
                    string.Join(", ", changed));
                var entry = Entry(AuditActions.UserUpdated, actorId, user)
                    .With("changedFields", changed)
                    .With("sessionsRevoked", securityRelevant);
                if (changed.Contains(nameof(AppUser.UserName))) entry.With("previousUserName", previousUserName).With("newUserName", user.UserName);
                if (changed.Contains(nameof(AppUser.RoleId))) entry.With("role", RoleName(user.RoleId));
                if (changed.Contains(nameof(AppUser.IsEnabled))) entry.With("isEnabled", user.IsEnabled);
                if (changed.Contains(nameof(AppUser.MustChangePassword))) entry.With("changeRequiredAtLogin", user.MustChangePassword);
                if (changed.Contains(nameof(AppUser.CanMarkMessagesRead))) entry.With("canMarkMessagesRead", user.CanMarkMessagesRead);
                if (changed.Contains(nameof(AppUser.CanDeleteMessages))) entry.With("canDeleteMessages", user.CanDeleteMessages);
                if (changed.Contains(nameof(AppUser.CanViewAllRecipients))) entry.With("canViewAllRecipients", user.CanViewAllRecipients);
                if (changed.Contains(nameof(AppUser.DefaultMailbox))) entry.With("defaultMailbox", user.DefaultMailbox ?? "Default");
                if (changed.Contains(nameof(AppUser.PasskeyRequired))) entry.With("mfaRequired", user.PasskeyRequired);
                if (changed.Contains(nameof(AppUser.DisplayName))) entry.With("displayName", user.DisplayName);
                await audit.RecordAsync(entry);
                return Success(await GetAsync(id, cancellationToken), securityRelevant);
            }
            finally
            {
                AdminChangeLock.Release();
            }
        }

        public async Task<UserAdminResult> ResetPasswordAsync(Guid actorId, Guid id, string newPassword,
            string confirmPassword, CancellationToken cancellationToken = default)
        {
            if (id == actorId)
            {
                return Invalid("Change your own password in the “Change password” menu.");
            }

            AppUser user = await dbContext.AppUsers.SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
            if (user == null)
            {
                return NotFound();
            }

            var errors = new List<string>();
            ValidateNewPassword(newPassword, confirmPassword, user.UserName, errors);
            if (errors.Count > 0)
            {
                return new UserAdminResult { Outcome = UserAdminOutcome.Invalid, Errors = errors };
            }

            // SetPassword zmienia SecurityStamp: wszystkie sesje użytkownika tracą ważność.
            passwordHasher.SetPassword(user, newPassword);
            user.MustChangePassword = true;
            user.FailedLoginCount = 0;
            user.LockoutEnd = null;
            user.UpdatedAt = UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Admin {ActorId} reset password of account {UserId}; change required at next login",
                actorId, user.Id);
            await audit.RecordAsync(Entry(AuditActions.UserPasswordReset, actorId, user)
                .With("changeRequiredAtLogin", true)
                .With("sessionsRevoked", true));
            return Success(await GetAsync(id, cancellationToken), sessionsRevoked: true);
        }

        public async Task<UserAdminResult> UnlockAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
        {
            AppUser user = await dbContext.AppUsers.SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
            if (user == null)
            {
                return NotFound();
            }

            user.FailedLoginCount = 0;
            user.LockoutEnd = null;
            user.UpdatedAt = UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Admin {ActorId} unlocked account {UserId}", actorId, user.Id);
            await audit.RecordAsync(Entry(AuditActions.UserUnlocked, actorId, user));
            return Success(await GetAsync(id, cancellationToken));
        }

        public async Task<UserAdminResult> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
        {
            if (id == actorId)
            {
                return Forbidden(SelfError);
            }

            await AdminChangeLock.WaitAsync(cancellationToken);
            try
            {
                AppUser user = await dbContext.AppUsers.SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
                if (user == null)
                {
                    return NotFound();
                }

                if (user.IsAdministrator && user.IsEnabled
                    && !await OtherActiveAdministratorExistsAsync(user.Id, cancellationToken))
                {
                    await audit.RecordAsync(Entry(AuditActions.UserDeleted, actorId, user, AuditOutcome.Denied).With("reason", "last_administrator"));
                    return Forbidden(LastAdminError);
                }

                var deletedEntry = Entry(AuditActions.UserDeleted, actorId, user).With("role", RoleName(user.RoleId));

                dbContext.AppUsers.Remove(user);
                await dbContext.SaveChangesAsync(cancellationToken);

                logger.LogInformation("Admin {ActorId} deleted account {UserId}", actorId, id);
                await audit.RecordAsync(deletedEntry.With("sessionsRevoked", true));
                return new UserAdminResult { Outcome = UserAdminOutcome.Succeeded, SessionsRevoked = true };
            }
            finally
            {
                AdminChangeLock.Release();
            }
        }

        private Task<bool> OtherActiveAdministratorExistsAsync(Guid excludedId, CancellationToken cancellationToken) =>
            dbContext.AppUsers.AnyAsync(u => u.Id != excludedId && u.RoleId == Role.AdministratorId && u.IsEnabled
                                             && u.PasswordHash != null, cancellationToken);

        private static void ValidateUserName(string userName, List<string> errors)
        {
            if (string.IsNullOrEmpty(userName))
            {
                errors.Add("The login is required.");
            }
            else if (userName.Length > MaxUserNameLength)
            {
                errors.Add($"The login can have at most {MaxUserNameLength} characters.");
            }
            else if (!UserNamePattern.IsMatch(userName))
            {
                errors.Add("The login can contain only letters, digits and the characters . _ @ - and must start with a letter or a digit.");
            }
        }

        private static string NormalizeDisplayName(string displayName, List<string> errors)
        {
            string value = displayName?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            if (value.Length > MaxDisplayNameLength)
            {
                errors.Add($"The display name can have at most {MaxDisplayNameLength} characters.");
            }

            if (value.Any(char.IsControl))
            {
                errors.Add("The display name cannot contain control characters.");
            }

            return value;
        }

        private static int? ParseRole(string role, List<string> errors)
        {
            if (string.Equals(role, Role.AdministratorName, StringComparison.OrdinalIgnoreCase))
            {
                return Role.AdministratorId;
            }

            if (string.Equals(role, Role.UserName, StringComparison.OrdinalIgnoreCase))
            {
                return Role.UserId;
            }

            errors.Add($"Unknown role. Allowed: {Role.AdministratorName}, {Role.UserName}.");
            return null;
        }

        /// <summary>Małe litery, bez spacji, dokładnie jeden znak '@' z niepustą częścią przed i po; null przy błędzie.</summary>
        private static string NormalizeEntraUpn(string value, List<string> errors)
        {
            string upn = value?.Trim().ToLowerInvariant();
            int at = upn?.IndexOf('@') ?? -1;
            if (string.IsNullOrEmpty(upn) || upn.Length > 256 || at <= 0 || at != upn.LastIndexOf('@') || at == upn.Length - 1
                || upn.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            {
                errors.Add("An Entra account needs an e-mail/UPN (for example user@contoso.example); use it as the login or enter it in the e-mail field.");
                return null;
            }

            return upn;
        }

        private void ValidateNewPassword(string password, string confirmPassword, string userName, List<string> errors)
        {
            if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            {
                errors.Add("The password and its confirmation do not match.");
            }

            errors.AddRange(passwordPolicy.Validate(password, userName));
        }

        private static AuditEntry Entry(string action, Guid actorId, AppUser user, AuditOutcome outcome = AuditOutcome.Success) =>
            new AuditEntry(action, outcome).Actor(actorId == Guid.Empty ? null : actorId, null)
                .Target(AuditTargets.User, user.Id, user.UserName);

        private static string RoleName(int roleId) =>
            roleId == Role.AdministratorId ? Role.AdministratorName : Role.UserName;

        private static AdminUserView ToView(AppUser user, DateTime now, int accessRuleCount = 0, UserExternalIdentity link = null, int passkeyCount = 0, bool globalPasskey = false) => new()
        {
            PasskeyRequiredGlobally = globalPasskey,
            PasskeyRequired = user.PasskeyRequired,
            PasskeyCount = passkeyCount,
            AuthMethod = link != null && string.IsNullOrEmpty(user.PasswordHash) ? AuthMethods.Entra : AuthMethods.Local,
            EntraUpn = link?.ExpectedUpn,
            EntraTenantId = link?.TenantId,
            EntraLinked = link?.ObjectId != null,
            Id = user.Id,
            UserName = user.UserName,
            DisplayName = user.DisplayName,
            Role = user.Role?.Name ?? RoleName(user.RoleId),
            IsEnabled = user.IsEnabled,
            MustChangePassword = user.MustChangePassword,
            CanMarkMessagesRead = user.CanMarkMessagesRead,
            CanDeleteMessages = user.CanDeleteMessages,
            CanViewAllRecipients = user.CanViewAllRecipients,
            DefaultMailbox = user.DefaultMailbox,
            IsLockedOut = user.LockoutEnd.HasValue && user.LockoutEnd.Value > now,
            LockoutEnd = user.LockoutEnd,
            CreatedAt = user.CreatedAt,
            UpdatedAt = user.UpdatedAt,
            LastLoginAt = user.LastLoginAt,
            AccessRuleCount = accessRuleCount,
        };

        private static UserAdminResult Success(AdminUserView user, bool sessionsRevoked = false) =>
            new() { Outcome = UserAdminOutcome.Succeeded, User = user, SessionsRevoked = sessionsRevoked };

        private static UserAdminResult NotFound() =>
            new() { Outcome = UserAdminOutcome.NotFound, Errors = new[] { "The user does not exist." } };

        private static UserAdminResult Invalid(string error) =>
            new() { Outcome = UserAdminOutcome.Invalid, Errors = new[] { error } };

        private static UserAdminResult Duplicate() =>
            new() { Outcome = UserAdminOutcome.DuplicateUserName, Errors = new[] { "A user with this login already exists." } };

        private static UserAdminResult Forbidden(string error) =>
            new() { Outcome = UserAdminOutcome.Forbidden, Errors = new[] { error } };
    }
}
