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

        Task<EntraOperationResult<EntraSettingsView>> UpdateSettingsAsync(EntraSettingsInput input, CancellationToken cancellationToken = default);

        /// <summary>Czy ten użytkownik może zalogować się hasłem. Administratorzy zawsze mogą (lokalny awaryjny dostęp).</summary>
        Task<bool> IsLocalLoginAllowedAsync(AppUser user, CancellationToken cancellationToken = default);

        /// <summary>Znajduje konto powiązane z tożsamością; nigdy nie tworzy kont.</summary>
        Task<EntraSignInResult> ResolveUserAsync(EntraIdentityClaims claims, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<EntraLinkView>> ListLinksAsync(CancellationToken cancellationToken = default);

        Task<EntraOperationResult<EntraLinkView>> SetLinkAsync(Guid userId, EntraLinkInput input, CancellationToken cancellationToken = default);

        Task<bool> RemoveLinkAsync(Guid userId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Logowanie przez Microsoft Entra ID (ADR-063): tylko uwierzytelnianie. Konta nie są tworzone automatycznie,
    /// uprawnienia pochodzą wyłącznie z lokalnego konta (rola, grupy lokalne, reguły dostępu); grupy z Entra są ignorowane.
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

        private EntraSettingsView ToView(EntraSettings s) => new()
        {
            IsEnabled = s.IsEnabled,
            TenantId = s.TenantId,
            ClientId = s.ClientId,
            Scopes = s.Scopes,
            RedirectUri = s.RedirectUri,
            LocalLoginEnabled = s.LocalLoginEnabled,
            ClientSecretConfigured = oidc.IsClientSecretConfigured,
        };

        public async Task<EntraSettingsView> GetSettingsViewAsync(CancellationToken cancellationToken = default) =>
            ToView(await GetSettingsAsync(cancellationToken));

        public async Task<EntraOperationResult<EntraSettingsView>> UpdateSettingsAsync(EntraSettingsInput input, CancellationToken cancellationToken = default)
        {
            if (input == null)
            {
                return EntraOperationResult<EntraSettingsView>.Fail("Request body is required.");
            }

            var errors = new List<string>();
            string tenant = input.TenantId?.Trim();
            string client = input.ClientId?.Trim();
            if (!string.IsNullOrEmpty(tenant) && !Guid.TryParse(tenant, out _))
            {
                errors.Add("Tenant ID must be a directory (tenant) GUID; 'common' and 'organizations' are not supported.");
            }

            if (!string.IsNullOrEmpty(client) && !Guid.TryParse(client, out _))
            {
                errors.Add("Client ID must be the application (client) GUID.");
            }

            if (input.IsEnabled && (string.IsNullOrEmpty(tenant) || string.IsNullOrEmpty(client)))
            {
                errors.Add("Tenant ID and Client ID are required to enable Entra ID sign-in.");
            }

            string scopes = string.Join(' ', (input.Scopes ?? "openid profile email")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal));
            if (scopes.Split(' ').Any(x => !AllowedScopes.Contains(x)) || !scopes.Split(' ').Contains("openid"))
            {
                errors.Add("Scopes must include 'openid' and may only add 'profile' and 'email'.");
            }

            string redirect = string.IsNullOrWhiteSpace(input.RedirectUri) ? null : input.RedirectUri.Trim();
            if (redirect != null)
            {
                bool ok = Uri.TryCreate(redirect, UriKind.Absolute, out Uri uri)
                    && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
                    && string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo);
                if (!ok)
                {
                    errors.Add("Redirect URI must be an absolute https URL (http only for localhost) without fragment.");
                }
            }

            if (!input.LocalLoginEnabled && !input.IsEnabled)
            {
                errors.Add("Password sign-in for users can be disabled only while Entra ID sign-in is enabled.");
            }

            if (errors.Count > 0)
            {
                return EntraOperationResult<EntraSettingsView>.Fail(errors.ToArray());
            }

            EntraSettings row = await db.EntraSettings.SingleOrDefaultAsync(s => s.Id == EntraSettings.SingletonId, cancellationToken);
            if (row == null)
            {
                row = new EntraSettings();
                db.EntraSettings.Add(row);
            }

            bool tenantChanged = !string.Equals(row.TenantId, tenant, StringComparison.OrdinalIgnoreCase);
            row.IsEnabled = input.IsEnabled;
            row.TenantId = string.IsNullOrEmpty(tenant) ? null : tenant.ToLowerInvariant();
            row.ClientId = string.IsNullOrEmpty(client) ? null : client.ToLowerInvariant();
            row.Scopes = scopes;
            row.RedirectUri = redirect;
            row.LocalLoginEnabled = input.LocalLoginEnabled;
            row.UpdatedAt = UtcNow;
            await db.SaveChangesAsync(cancellationToken);

            await audit.RecordAsync(new AuditEntry(AuditActions.EntraSettingsUpdated)
                .With("enabled", row.IsEnabled)
                .With("localLoginEnabled", row.LocalLoginEnabled)
                .With("tenantChanged", tenantChanged));
            return EntraOperationResult<EntraSettingsView>.Ok(ToView(row));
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
            return s.LocalLoginEnabled || !s.IsEnabled;
        }

        public async Task<EntraSignInResult> ResolveUserAsync(EntraIdentityClaims claims, CancellationToken cancellationToken = default)
        {
            EntraSettings settings = await GetSettingsAsync(cancellationToken);
            if (!settings.IsEnabled)
            {
                return new EntraSignInResult { Outcome = EntraSignInOutcome.Disabled };
            }

            string tenant = claims?.TenantId?.Trim().ToLowerInvariant();
            string oid = claims?.ObjectId?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(tenant) || string.IsNullOrEmpty(oid) || !string.Equals(tenant, settings.TenantId, StringComparison.OrdinalIgnoreCase))
            {
                return new EntraSignInResult { Outcome = EntraSignInOutcome.TenantMismatch };
            }

            UserExternalIdentity identity = await db.UserExternalIdentities.Include(i => i.User).ThenInclude(u => u.Role)
                .SingleOrDefaultAsync(i => i.TenantId == tenant && i.ObjectId == oid, cancellationToken);

            if (identity == null)
            {
                // Pierwsze logowanie: jednorazowe dopasowanie do wpisu przygotowanego przez administratora.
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
                    ObjectId = i.ObjectId,
                    ExpectedUpn = i.ExpectedUpn,
                    CreatedAt = i.CreatedAt,
                    LinkedAt = i.LinkedAt,
                    LastLoginAt = i.LastLoginAt,
                }).ToListAsync(cancellationToken);

        public async Task<EntraOperationResult<EntraLinkView>> SetLinkAsync(Guid userId, EntraLinkInput input, CancellationToken cancellationToken = default)
        {
            AppUser user = await db.AppUsers.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            if (user == null)
            {
                return EntraOperationResult<EntraLinkView>.Missing();
            }

            EntraSettings settings = await GetSettingsAsync(cancellationToken);
            if (string.IsNullOrEmpty(settings.TenantId))
            {
                return EntraOperationResult<EntraLinkView>.Fail("Set the Tenant ID in the Entra ID settings first.");
            }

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
