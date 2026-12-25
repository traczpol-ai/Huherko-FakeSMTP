using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Server.Entra
{
    public interface IEntraSignInService
    {
        Task<EntraSettings> GetSettingsAsync(CancellationToken cancellationToken = default);

        Task<EntraSettingsView> GetSettingsViewAsync(CancellationToken cancellationToken = default);

        /// <summary>Ustawienia wspólne (logowanie hasłem zwykłych użytkowników). Dzierżawcy mają osobne metody.</summary>
        Task<EntraOperationResult<EntraSettingsView>> UpdateSettingsAsync(EntraSettingsInput input, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<EntraTenant>> ListTenantsAsync(CancellationToken cancellationToken = default);

        Task<IReadOnlyList<EntraTenantView>> ListTenantViewsAsync(CancellationToken cancellationToken = default);

        /// <summary>Dzierżawca o danym Id (null, gdy brak). Z ustawioną flagą dawnego sekretu, jeśli jest najstarszy.</summary>
        Task<EntraTenant> GetTenantAsync(Guid id, CancellationToken cancellationToken = default);

        Task<EntraOperationResult<EntraTenantView>> CreateTenantAsync(EntraTenantInput input, CancellationToken cancellationToken = default);

        /// <summary>The errors that <see cref="CreateTenantAsync"/> would report; saves nothing.</summary>
        Task<IReadOnlyList<string>> ValidateNewTenantAsync(EntraTenantInput input, CancellationToken cancellationToken = default);

        Task<EntraOperationResult<EntraTenantView>> UpdateTenantAsync(Guid id, EntraTenantInput input, CancellationToken cancellationToken = default);

        /// <summary>Usuwa dzierżawcę; odmowa, gdy są do niego powiązane konta (najpierw trzeba je odpiąć).</summary>
        Task<EntraOperationResult<bool>> DeleteTenantAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>Czy ten użytkownik może zalogować się hasłem. Administratorzy zawsze mogą (lokalny awaryjny dostęp).</summary>
        Task<bool> IsLocalLoginAllowedAsync(AppUser user, CancellationToken cancellationToken = default);

        /// <summary>Znajduje konto powiązane z tożsamością; nigdy nie tworzy kont.</summary>
        Task<EntraSignInResult> ResolveUserAsync(EntraIdentityClaims claims, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<EntraLinkView>> ListLinksAsync(CancellationToken cancellationToken = default);

        Task<EntraOperationResult<EntraLinkView>> SetLinkAsync(Guid userId, EntraLinkInput input, CancellationToken cancellationToken = default);

        Task<bool> RemoveLinkAsync(Guid userId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Logowanie przez Microsoft Entra ID (ADR-063, ADR-072): tylko uwierzytelnianie, wielu dzierżawców. Konta nie są tworzone
    /// automatycznie, uprawnienia pochodzą wyłącznie z lokalnego konta (rola, grupy lokalne, reguły dostępu); grupy z Entra są
    /// ignorowane. Konto jest powiązane z jednym dzierżawcą, a tożsamość to para (dzierżawca, oid).
    /// </summary>
    public class EntraSignInService : IEntraSignInService
    {
        public static readonly string[] AllowedScopes = { "openid", "profile", "email" };

        private readonly FakeSmtpDbContext db;
        private readonly IEntraOidcClient oidc;
        private readonly IAuditLog audit;
        private readonly TimeProvider clock;

        public EntraSignInService(FakeSmtpDbContext db, IEntraOidcClient oidc, IAuditLog audit = null, TimeProvider clock = null)
        {
            this.db = db;
            this.oidc = oidc;
            this.audit = audit ?? NullAuditLog.Instance;
            this.clock = clock ?? TimeProvider.System;
        }

        private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

        public async Task<EntraSettings> GetSettingsAsync(CancellationToken cancellationToken = default) =>
            await db.EntraSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == EntraSettings.SingletonId, cancellationToken)
            ?? new EntraSettings();

        public async Task<EntraSettingsView> GetSettingsViewAsync(CancellationToken cancellationToken = default)
        {
            EntraSettings s = await GetSettingsAsync(cancellationToken);
            return await ToSettingsViewAsync(s, cancellationToken);
        }

        private async Task<EntraSettingsView> ToSettingsViewAsync(EntraSettings s, CancellationToken cancellationToken) => new()
        {
            IsEnabled = await db.EntraTenants.AnyAsync(t => t.IsEnabled, cancellationToken),
            LocalLoginEnabled = s.LocalLoginEnabled,
            TenantCount = await db.EntraTenants.CountAsync(cancellationToken),
        };

        public async Task<EntraOperationResult<EntraSettingsView>> UpdateSettingsAsync(EntraSettingsInput input, CancellationToken cancellationToken = default)
        {
            if (input == null)
            {
                return EntraOperationResult<EntraSettingsView>.Fail("Request body is required.");
            }

            if (!input.LocalLoginEnabled && !await db.EntraTenants.AnyAsync(t => t.IsEnabled, cancellationToken))
            {
                return EntraOperationResult<EntraSettingsView>.Fail("Password sign-in for users can be disabled only while at least one Entra ID tenant is enabled.");
            }

            EntraSettings row = await db.EntraSettings.SingleOrDefaultAsync(s => s.Id == EntraSettings.SingletonId, cancellationToken);
            if (row == null)
            {
                row = new EntraSettings();
                db.EntraSettings.Add(row);
            }

            row.LocalLoginEnabled = input.LocalLoginEnabled;
            row.UpdatedAt = UtcNow;
            await db.SaveChangesAsync(cancellationToken);

            await audit.RecordAsync(new AuditEntry(AuditActions.EntraSettingsUpdated)
                .With("localLoginEnabled", row.LocalLoginEnabled));
            return EntraOperationResult<EntraSettingsView>.Ok(await ToSettingsViewAsync(row, cancellationToken));
        }

        // ---------------------------------------------------------------------------------------------------
        // Dzierżawcy
        // ---------------------------------------------------------------------------------------------------

        public async Task<IReadOnlyList<EntraTenant>> ListTenantsAsync(CancellationToken cancellationToken = default)
        {
            List<EntraTenant> list = await db.EntraTenants.AsNoTracking().OrderBy(t => t.CreatedAt).ThenBy(t => t.Name).ToListAsync(cancellationToken);
            if (list.Count > 0)
            {
                list[0].UsesLegacySecret = true;
            }

            return list;
        }

        public async Task<EntraTenant> GetTenantAsync(Guid id, CancellationToken cancellationToken = default) =>
            (await ListTenantsAsync(cancellationToken)).FirstOrDefault(t => t.Id == id);

        public async Task<IReadOnlyList<EntraTenantView>> ListTenantViewsAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<EntraTenant> tenants = await ListTenantsAsync(cancellationToken);
            Dictionary<string, int> counts = (await db.UserExternalIdentities.AsNoTracking().GroupBy(i => i.TenantId)
                .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken)).ToDictionary(x => x.Key, x => x.Count);
            return tenants.Select(t => ToView(t, counts.GetValueOrDefault(t.TenantId))).ToList();
        }

        private EntraTenantView ToView(EntraTenant t, int linked) => new()
        {
            Id = t.Id,
            Name = t.Name,
            TenantId = t.TenantId,
            ClientId = t.ClientId,
            Scopes = t.Scopes,
            RedirectUri = t.RedirectUri,
            IsEnabled = t.IsEnabled,
            ClientSecretConfigured = oidc.IsClientSecretConfigured(t),
            LinkedAccounts = linked,
        };

        private async Task<List<string>> ValidateTenantAsync(EntraTenantInput input, Guid? existingId, CancellationToken cancellationToken)
        {
            var errors = new List<string>();
            string name = input.Name?.Trim();
            string tenant = input.TenantId?.Trim();
            string client = input.ClientId?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 100)
            {
                errors.Add("Name is required (up to 100 characters).");
            }

            if (string.IsNullOrEmpty(tenant) || !Guid.TryParse(tenant, out _))
            {
                errors.Add("Tenant ID must be a directory (tenant) GUID; 'common' and 'organizations' are not supported.");
            }

            if (string.IsNullOrEmpty(client) || !Guid.TryParse(client, out _))
            {
                errors.Add("Client ID must be the application (client) GUID.");
            }

            string scopes = NormalizeScopes(input.Scopes);
            if (scopes.Split(' ').Any(x => !AllowedScopes.Contains(x)) || !scopes.Split(' ').Contains("openid"))
            {
                errors.Add("Scopes must include 'openid' and may only add 'profile' and 'email'.");
            }

            if (!string.IsNullOrWhiteSpace(input.RedirectUri))
            {
                bool ok = Uri.TryCreate(input.RedirectUri.Trim(), UriKind.Absolute, out Uri uri)
                    && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
                    && string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo);
                if (!ok)
                {
                    errors.Add("Redirect URI must be an absolute https URL (http only for localhost) without fragment.");
                }
            }

            if (errors.Count == 0)
            {
                string normalized = Guid.Parse(tenant).ToString("D");
                Guid self = existingId ?? Guid.Empty;
                if (await db.EntraTenants.AnyAsync(t => t.TenantId == normalized && t.Id != self, cancellationToken))
                {
                    errors.Add("This Tenant ID is already configured.");
                }

                if (await db.EntraTenants.AnyAsync(t => t.Name == name && t.Id != self, cancellationToken))
                {
                    errors.Add("A tenant with this name already exists.");
                }
            }

            return errors;
        }

        public async Task<IReadOnlyList<string>> ValidateNewTenantAsync(EntraTenantInput input, CancellationToken cancellationToken = default) =>
            await ValidateTenantAsync(input, null, cancellationToken);

        private static string NormalizeScopes(string scopes) =>
            string.Join(' ', (string.IsNullOrWhiteSpace(scopes) ? "openid profile email" : scopes)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal));

        public async Task<EntraOperationResult<EntraTenantView>> CreateTenantAsync(EntraTenantInput input, CancellationToken cancellationToken = default)
        {
            if (input == null)
            {
                return EntraOperationResult<EntraTenantView>.Fail("Request body is required.");
            }

            List<string> errors = await ValidateTenantAsync(input, null, cancellationToken);
            if (errors.Count > 0)
            {
                return EntraOperationResult<EntraTenantView>.Fail(errors.ToArray());
            }

            var row = new EntraTenant
            {
                Name = input.Name.Trim(),
                TenantId = Guid.Parse(input.TenantId.Trim()).ToString("D"),
                ClientId = Guid.Parse(input.ClientId.Trim()).ToString("D"),
                Scopes = NormalizeScopes(input.Scopes),
                RedirectUri = string.IsNullOrWhiteSpace(input.RedirectUri) ? null : input.RedirectUri.Trim(),
                IsEnabled = input.IsEnabled,
                CreatedAt = UtcNow,
                UpdatedAt = UtcNow,
            };
            db.EntraTenants.Add(row);
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.EntraTenantCreated).With("name", row.Name).With("enabled", row.IsEnabled));
            return EntraOperationResult<EntraTenantView>.Ok(ToView(row, 0));
        }

        public async Task<EntraOperationResult<EntraTenantView>> UpdateTenantAsync(Guid id, EntraTenantInput input, CancellationToken cancellationToken = default)
        {
            EntraTenant row = await db.EntraTenants.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
            if (row == null)
            {
                return EntraOperationResult<EntraTenantView>.Missing();
            }

            if (input == null)
            {
                return EntraOperationResult<EntraTenantView>.Fail("Request body is required.");
            }

            List<string> errors = await ValidateTenantAsync(input, id, cancellationToken);
            string newTenantId = errors.Count == 0 ? Guid.Parse(input.TenantId.Trim()).ToString("D") : row.TenantId;
            int linked = await db.UserExternalIdentities.CountAsync(i => i.TenantId == row.TenantId, cancellationToken);
            if (errors.Count == 0 && !string.Equals(newTenantId, row.TenantId, StringComparison.Ordinal) && linked > 0)
            {
                errors.Add("The Tenant ID cannot be changed while accounts are linked to this tenant; unlink them first.");
            }

            if (errors.Count == 0 && !input.IsEnabled && row.IsEnabled)
            {
                errors.AddRange(await LastEnabledGuardAsync(id, cancellationToken));
            }

            if (errors.Count > 0)
            {
                return EntraOperationResult<EntraTenantView>.Fail(errors.ToArray());
            }

            bool tenantChanged = !string.Equals(newTenantId, row.TenantId, StringComparison.Ordinal);
            row.Name = input.Name.Trim();
            row.TenantId = newTenantId;
            row.ClientId = Guid.Parse(input.ClientId.Trim()).ToString("D");
            row.Scopes = NormalizeScopes(input.Scopes);
            row.RedirectUri = string.IsNullOrWhiteSpace(input.RedirectUri) ? null : input.RedirectUri.Trim();
            row.IsEnabled = input.IsEnabled;
            row.UpdatedAt = UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.EntraTenantUpdated)
                .With("name", row.Name).With("enabled", row.IsEnabled).With("tenantChanged", tenantChanged));
            return EntraOperationResult<EntraTenantView>.Ok(ToView(row, linked));
        }

        /// <summary>Nie wolno wyłączyć ani usunąć ostatniego włączonego dzierżawcy, gdy zwykli użytkownicy nie mogą logować się hasłem.</summary>
        private async Task<IEnumerable<string>> LastEnabledGuardAsync(Guid tenantRowId, CancellationToken cancellationToken)
        {
            EntraSettings settings = await GetSettingsAsync(cancellationToken);
            if (!settings.LocalLoginEnabled && !await db.EntraTenants.AnyAsync(t => t.IsEnabled && t.Id != tenantRowId, cancellationToken))
            {
                return new[] { "This is the last enabled tenant and password sign-in for users is turned off; turn password sign-in back on first." };
            }

            return Array.Empty<string>();
        }

        public async Task<EntraOperationResult<bool>> DeleteTenantAsync(Guid id, CancellationToken cancellationToken = default)
        {
            EntraTenant row = await db.EntraTenants.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
            if (row == null)
            {
                return EntraOperationResult<bool>.Missing();
            }

            int linked = await db.UserExternalIdentities.CountAsync(i => i.TenantId == row.TenantId, cancellationToken);
            if (linked > 0)
            {
                return EntraOperationResult<bool>.Fail($"{linked} account(s) are linked to this tenant; unlink them before deleting it.");
            }

            if (row.IsEnabled)
            {
                string[] guard = (await LastEnabledGuardAsync(id, cancellationToken)).ToArray();
                if (guard.Length > 0)
                {
                    return EntraOperationResult<bool>.Fail(guard);
                }
            }

            db.EntraTenants.Remove(row);
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.EntraTenantDeleted).With("name", row.Name));
            return EntraOperationResult<bool>.Ok(true);
        }

        public async Task<bool> IsLocalLoginAllowedAsync(AppUser user, CancellationToken cancellationToken = default)
        {
            if (user == null)
            {
                return false;
            }

            if (user.IsAdministrator)
            {
                return true;
            }

            EntraSettings s = await GetSettingsAsync(cancellationToken);
            return s.LocalLoginEnabled || !await db.EntraTenants.AnyAsync(t => t.IsEnabled, cancellationToken);
        }

        public async Task<EntraSignInResult> ResolveUserAsync(EntraIdentityClaims claims, CancellationToken cancellationToken = default)
        {
            List<EntraTenant> enabled = await db.EntraTenants.AsNoTracking().Where(t => t.IsEnabled).ToListAsync(cancellationToken);
            if (enabled.Count == 0)
            {
                return new EntraSignInResult { Outcome = EntraSignInOutcome.Disabled };
            }

            string tenant = claims?.TenantId?.Trim().ToLowerInvariant();
            string oid = claims?.ObjectId?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(tenant) || string.IsNullOrEmpty(oid) || !enabled.Any(t => string.Equals(t.TenantId, tenant, StringComparison.OrdinalIgnoreCase)))
            {
                return new EntraSignInResult { Outcome = EntraSignInOutcome.TenantMismatch };
            }

            UserExternalIdentity identity = await db.UserExternalIdentities.Include(i => i.User).ThenInclude(u => u.Role)
                .SingleOrDefaultAsync(i => i.TenantId == tenant && i.ObjectId == oid, cancellationToken);

            if (identity == null)
            {
                // Pierwsze logowanie: jednorazowe dopasowanie do wpisu przygotowanego przez administratora, tylko w tym dzierżawcy.
                string upn = claims.Upn?.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(upn))
                {
                    List<UserExternalIdentity> pending = await db.UserExternalIdentities.Include(i => i.User).ThenInclude(u => u.Role)
                        .Where(i => i.TenantId == tenant && i.ObjectId == null && i.ExpectedUpn == upn)
                        .Take(2).ToListAsync(cancellationToken);
                    if (pending.Count == 1)
                    {
                        identity = pending[0];
                        identity.ObjectId = oid;
                        identity.LinkedAt = UtcNow;
                        try
                        {
                            await db.SaveChangesAsync(cancellationToken);
                        }
                        catch (DbUpdateException)
                        {
                            return new EntraSignInResult { Outcome = EntraSignInOutcome.NotLinked };
                        }
                    }
                }
            }

            if (identity == null)
            {
                return new EntraSignInResult { Outcome = EntraSignInOutcome.NotLinked };
            }

            AppUser user = identity.User;
            if (user == null || !user.IsEnabled)
            {
                return new EntraSignInResult { Outcome = EntraSignInOutcome.AccountDisabled, User = user };
            }

            DateTime now = UtcNow;
            identity.LastLoginAt = now;
            user.LastLoginAt = now;
            await db.SaveChangesAsync(cancellationToken);
            user.GroupGrants = await UserGroupPermissions.LoadAsync(db, user.Id, cancellationToken);
            return new EntraSignInResult { Outcome = EntraSignInOutcome.Succeeded, User = user };
        }

        public async Task<IReadOnlyList<EntraLinkView>> ListLinksAsync(CancellationToken cancellationToken = default) =>
            await db.UserExternalIdentities.AsNoTracking().OrderBy(i => i.User.NormalizedUserName)
                .Select(i => new EntraLinkView
                {
                    UserId = i.UserId,
                    UserName = i.User.UserName,
                    TenantId = i.TenantId,
                    TenantName = db.EntraTenants.Where(t => t.TenantId == i.TenantId).Select(t => t.Name).FirstOrDefault(),
                    ObjectId = i.ObjectId,
                    ExpectedUpn = i.ExpectedUpn,
                    CreatedAt = i.CreatedAt,
                    LinkedAt = i.LinkedAt,
                    LastLoginAt = i.LastLoginAt,
                }).ToListAsync(cancellationToken);

        /// <summary>Wybiera skonfigurowanego dzierżawcę po Tenant ID; bez wskazania działa tylko, gdy jest dokładnie jeden.</summary>
        public async Task<EntraOperationResult<EntraTenant>> PickTenantAsync(string tenantId, CancellationToken cancellationToken)
        {
            IReadOnlyList<EntraTenant> all = await ListTenantsAsync(cancellationToken);
            if (all.Count == 0)
            {
                return EntraOperationResult<EntraTenant>.Fail("Add an Entra ID tenant in the Entra ID settings first.");
            }

            string wanted = tenantId?.Trim();
            if (string.IsNullOrEmpty(wanted))
            {
                return all.Count == 1
                    ? EntraOperationResult<EntraTenant>.Ok(all[0])
                    : EntraOperationResult<EntraTenant>.Fail("Choose the Entra ID tenant of this account.");
            }

            EntraTenant match = all.FirstOrDefault(t => string.Equals(t.TenantId, wanted, StringComparison.OrdinalIgnoreCase));
            return match != null
                ? EntraOperationResult<EntraTenant>.Ok(match)
                : EntraOperationResult<EntraTenant>.Fail("The selected Entra ID tenant is not configured.");
        }

        public async Task<EntraOperationResult<EntraLinkView>> SetLinkAsync(Guid userId, EntraLinkInput input, CancellationToken cancellationToken = default)
        {
            AppUser user = await db.AppUsers.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            if (user == null)
            {
                return EntraOperationResult<EntraLinkView>.Missing();
            }

            EntraOperationResult<EntraTenant> picked = await PickTenantAsync(input?.TenantId, cancellationToken);
            if (!picked.Succeeded)
            {
                return EntraOperationResult<EntraLinkView>.Fail(picked.Errors.ToArray());
            }

            EntraTenant settings = picked.Value;
            string upn = input?.ExpectedUpn?.Trim().ToLowerInvariant();
            string oid = input?.ObjectId?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(upn) && string.IsNullOrEmpty(oid))
            {
                return EntraOperationResult<EntraLinkView>.Fail("Provide the user's Entra UPN/e-mail, the object ID, or both.");
            }

            if (!string.IsNullOrEmpty(oid))
            {
                if (!Guid.TryParse(oid, out Guid parsed))
                {
                    return EntraOperationResult<EntraLinkView>.Fail("Object ID must be a GUID.");
                }

                oid = parsed.ToString("D");
            }

            if (upn != null && (upn.Length > 256 || !upn.Contains('@')))
            {
                return EntraOperationResult<EntraLinkView>.Fail("UPN/e-mail must look like user@domain.");
            }

            if (!string.IsNullOrEmpty(oid)
                && await db.UserExternalIdentities.AnyAsync(i => i.TenantId == settings.TenantId && i.ObjectId == oid && i.UserId != userId, cancellationToken))
            {
                return EntraOperationResult<EntraLinkView>.Fail("This Entra object is already linked to another account.");
            }

            if (!string.IsNullOrEmpty(upn) && string.IsNullOrEmpty(oid)
                && await db.UserExternalIdentities.AnyAsync(i => i.TenantId == settings.TenantId && i.ObjectId == null && i.ExpectedUpn == upn && i.UserId != userId, cancellationToken))
            {
                return EntraOperationResult<EntraLinkView>.Fail("This Entra e-mail/UPN is already waiting on another account in this tenant.");
            }

            UserExternalIdentity row = await db.UserExternalIdentities.SingleOrDefaultAsync(i => i.UserId == userId, cancellationToken);
            if (row == null)
            {
                row = new UserExternalIdentity { UserId = userId };
                db.UserExternalIdentities.Add(row);
            }

            row.TenantId = settings.TenantId;
            row.ExpectedUpn = string.IsNullOrEmpty(upn) ? null : upn;
            row.ObjectId = string.IsNullOrEmpty(oid) ? null : oid;
            row.LinkedAt = row.ObjectId == null ? null : UtcNow;
            row.CreatedAt = UtcNow;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                return EntraOperationResult<EntraLinkView>.Fail("This Entra object is already linked to another account.");
            }

            await audit.RecordAsync(new AuditEntry(AuditActions.EntraLinkSet)
                .Target(AuditTargets.User, user.Id, user.UserName)
                .With("pending", row.ObjectId == null));
            return EntraOperationResult<EntraLinkView>.Ok(new EntraLinkView
            {
                UserId = user.Id,
                UserName = user.UserName,
                TenantId = row.TenantId,
                TenantName = settings.Name,
                ObjectId = row.ObjectId,
                ExpectedUpn = row.ExpectedUpn,
                CreatedAt = row.CreatedAt,
                LinkedAt = row.LinkedAt,
                LastLoginAt = row.LastLoginAt,
            });
        }

        public async Task<bool> RemoveLinkAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            UserExternalIdentity row = await db.UserExternalIdentities.Include(i => i.User).SingleOrDefaultAsync(i => i.UserId == userId, cancellationToken);
            if (row == null)
            {
                return false;
            }

            db.UserExternalIdentities.Remove(row);
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.EntraLinkRemoved).Target(AuditTargets.User, userId, row.User?.UserName));
            return true;
        }
    }
}
