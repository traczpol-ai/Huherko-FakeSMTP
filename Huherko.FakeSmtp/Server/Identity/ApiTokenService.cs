using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Format tokenu API: <c>fakesmtp_&lt;prefiks 8 hex&gt;_&lt;sekret base64url&gt;</c> (O2, ADR-042). Od ADR-076 długość sekretu
    /// wynika z ustawionej przez administratora długości całego tokenu (64–128 znaków); starsze tokeny (sekret 43 znaki) nadal są poprawne.
    /// </summary>
    public static class ApiTokenFormat
    {
        public const string Marker = "fakesmtp_";

        /// <summary>Długość znacznika, prefiksu i dwóch separatorów: <c>fakesmtp_</c> + 8 + <c>_</c>.</summary>
        public const int HeaderLength = 9 + 8 + 1;

        private static readonly Regex Shape = new("^fakesmtp_([0-9a-f]{8})_([A-Za-z0-9_-]{43,256})$", RegexOptions.CultureInvariant);

        /// <summary>Tworzy token o podanej całkowitej długości (znaki); sekret ma wtedy <c>totalLength - 18</c> znaków base64url (&gt;= 276 bitów przy 64).</summary>
        public static string Generate(out string prefix, int totalLength = ApiTokenSettings.MinTokenLength)
        {
            prefix = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            int secretLength = totalLength - HeaderLength;
            string secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes((secretLength * 6 + 7) / 8 + 1))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return Marker + prefix + "_" + secret[..secretLength];
        }

        /// <summary>
        /// Wskazówka dla administratora: trzy pierwsze i trzy ostatnie znaki tokenu. Pierwsze trzy to stały początek
        /// <c>fak</c>, więc ujawnione są tylko trzy znaki sekretu (18 bitów z co najmniej 276), co nie ułatwia odgadnięcia tokenu.
        /// </summary>
        public static string MakeHint(string token) => token[..3] + "…" + token[^3..];

        public static bool TryParse(string token, out string prefix)
        {
            Match match = token == null ? Match.Empty : Shape.Match(token);
            prefix = match.Success ? match.Groups[1].Value : null;
            return match.Success;
        }

        /// <summary>SHA-256 całego tokenu (hex). Sekret ma 256 bitów losowości, więc wolny hasher nie jest potrzebny.</summary>
        public static string Hash(string token) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

        /// <summary>Postać do wyświetlenia: prefiks bez sekretu.</summary>
        public static string Display(string prefix) => Marker + prefix + "_…";
    }

    public class ApiTokenView
    {
        public Guid Id { get; set; }

        public string Name { get; set; }

        /// <summary>Jawny początek tokenu, np. <c>fakesmtp_1a2b3c4d_…</c>.</summary>
        public string Display { get; set; }

        /// <summary>Trzy pierwsze i trzy ostatnie znaki tokenu (<c>fak…x9Q</c>) albo null dla tokenów sprzed ADR-076.</summary>
        public string Hint { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime? ExpiresAt { get; set; }

        public DateTime? LastUsedAt { get; set; }

        public DateTime? RevokedAt { get; set; }

        /// <summary><c>active</c>, <c>expired</c> albo <c>revoked</c>.</summary>
        public string Status { get; set; }
    }

    /// <summary>Token w zestawieniu administratora: widok tokenu z właścicielem.</summary>
    public class AdminApiTokenView : ApiTokenView
    {
        public Guid UserId { get; set; }

        public string UserName { get; set; }
    }

    public class ApiTokenSettingsView
    {
        public int TokenLength { get; set; }

        public int DefaultExpiryDays { get; set; }

        public int MaxExpiryDays { get; set; }

        public int MinTokenLength { get; set; } = ApiTokenSettings.MinTokenLength;

        public int MaxTokenLength { get; set; } = ApiTokenSettings.MaxTokenLength;

        public int HardMaxExpiryDays { get; set; } = ApiTokenSettings.HardMaxExpiryDays;
    }

    public class ApiTokenSettingsInput
    {
        public int TokenLength { get; set; }

        public int DefaultExpiryDays { get; set; }

        public int MaxExpiryDays { get; set; }
    }

    public class ApiTokenSettingsResult
    {
        public bool Succeeded => Errors.Count == 0;

        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        public ApiTokenSettingsView Settings { get; init; }
    }

    public class ApiTokenCreateResult
    {
        public bool Succeeded => Errors.Count == 0;

        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        public ApiTokenView Token { get; init; }

        /// <summary>Pełny token: pokazywany jeden raz, nigdzie nie zapisywany.</summary>
        public string Secret { get; init; }
    }

    public sealed class ApiTokenValidation
    {
        public AppUser User { get; init; }

        public Guid TokenId { get; init; }

        public bool Succeeded => User != null;
    }

    public interface IApiTokenService
    {
        Task<ApiTokenCreateResult> CreateAsync(Guid userId, string name, int? expiresInDays, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<ApiTokenView>> ListAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>ADR-076: wszystkie tokeny wszystkich kont (bez wartości; tylko wskazówka 3 + 3 znaki).</summary>
        Task<IReadOnlyList<AdminApiTokenView>> ListAllAsync(CancellationToken cancellationToken = default);

        /// <summary>ADR-076: administrator unieważnia wszystkie aktywne tokeny konta (reset). Zwraca liczbę unieważnionych; null, gdy konta nie ma.</summary>
        Task<int?> RevokeAllAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<ApiTokenSettingsView> GetSettingsAsync(CancellationToken cancellationToken = default);

        Task<ApiTokenSettingsResult> UpdateSettingsAsync(ApiTokenSettingsInput input, CancellationToken cancellationToken = default);

        /// <summary>Unieważnia token użytkownika. <c>false</c>, gdy tokenu nie ma (albo należy do kogoś innego).</summary>
        Task<bool> RevokeAsync(Guid userId, Guid tokenId, bool byAdministrator, CancellationToken cancellationToken = default);

        /// <summary>Sprawdza token z nagłówka <c>Authorization: Bearer</c>; przy sukcesie zwraca aktywnego właściciela z rolą.</summary>
        Task<ApiTokenValidation> ValidateAsync(string token, CancellationToken cancellationToken = default);
    }

    public class ApiTokenService : IApiTokenService
    {
        public const int DefaultExpiryDays = 90;
        public const int MaxExpiryDays = ApiTokenSettings.HardMaxExpiryDays;
        public const int MaxActiveTokensPerUser = 20;
        public const int MaxNameLength = 128;

        /// <summary>Jak często najwyżej zapisujemy <c>LastUsedAt</c>.</summary>
        public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

        /// <summary>Odmowa dla tego samego tokenu i powodu trafia do audytu najwyżej raz na ten okres (np. stary token w cronie).</summary>
        public static readonly TimeSpan DeniedAuditInterval = TimeSpan.FromHours(1);

        private static readonly ConcurrentDictionary<(Guid, string), DateTime> LastDeniedAudit = new();

        private readonly FakeSmtpDbContext dbContext;
        private readonly IAuditLog audit;
        private readonly TimeProvider clock;

        public ApiTokenService(FakeSmtpDbContext dbContext, IAuditLog audit = null, TimeProvider clock = null)
        {
            this.dbContext = dbContext;
            this.audit = audit ?? NullAuditLog.Instance;
            this.clock = clock ?? TimeProvider.System;
        }

        private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

        public async Task<ApiTokenCreateResult> CreateAsync(Guid userId, string name, int? expiresInDays,
            CancellationToken cancellationToken = default)
        {
            var errors = new List<string>();
            name = name?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                errors.Add("Token name is required.");
            }
            else if (name.Length > MaxNameLength || name.Any(char.IsControl))
            {
                errors.Add($"Token name must be at most {MaxNameLength} printable characters.");
            }

            ApiTokenSettingsView settings = await GetSettingsAsync(cancellationToken);
            int days = expiresInDays ?? Math.Min(settings.DefaultExpiryDays, settings.MaxExpiryDays);
            if (days < 1 || days > settings.MaxExpiryDays)
            {
                errors.Add($"Token lifetime must be between 1 and {settings.MaxExpiryDays} days (set by the administrator).");
            }

            AppUser user = await dbContext.AppUsers.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            if (user == null || !user.IsEnabled)
            {
                errors.Add("User not found.");
            }

            DateTime now = UtcNow;
            if (errors.Count == 0)
            {
                int active = await dbContext.ApiTokens.CountAsync(
                    t => t.UserId == userId && t.RevokedAt == null && (t.ExpiresAt == null || t.ExpiresAt > now), cancellationToken);
                if (active >= MaxActiveTokensPerUser)
                {
                    errors.Add($"At most {MaxActiveTokensPerUser} active tokens per user. Revoke one first.");
                }
            }

            if (errors.Count > 0)
            {
                return new ApiTokenCreateResult { Errors = errors };
            }

            string secret = ApiTokenFormat.Generate(out string prefix, settings.TokenLength);
            var token = new ApiToken
            {
                UserId = userId,
                Name = name,
                TokenPrefix = prefix,
                Hint = ApiTokenFormat.MakeHint(secret),
                TokenHash = ApiTokenFormat.Hash(secret),
                CreatedAt = now,
                ExpiresAt = now.AddDays(days),
            };
            dbContext.ApiTokens.Add(token);
            await dbContext.SaveChangesAsync(cancellationToken);

            await audit.RecordAsync(new AuditEntry(AuditActions.ApiTokenCreated)
                .Target(AuditTargets.ApiToken, token.Id, name)
                .With("userId", user.Id)
                .With("userName", user.UserName)
                .With("prefix", prefix)
                .With("hint", token.Hint)
                .With("length", secret.Length)
                .With("expiresAt", token.ExpiresAt), cancellationToken);

            return new ApiTokenCreateResult { Token = ToView(token, now), Secret = secret };
        }

        public async Task<IReadOnlyList<ApiTokenView>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            DateTime now = UtcNow;
            List<ApiToken> rows = await dbContext.ApiTokens.AsNoTracking().Where(t => t.UserId == userId)
                .OrderByDescending(t => t.CreatedAt).ToListAsync(cancellationToken);
            return rows.Select(t => ToView(t, now)).ToList();
        }

        public async Task<IReadOnlyList<AdminApiTokenView>> ListAllAsync(CancellationToken cancellationToken = default)
        {
            DateTime now = UtcNow;
            List<ApiToken> rows = await dbContext.ApiTokens.AsNoTracking().Include(t => t.User)
                .OrderByDescending(t => t.CreatedAt).ToListAsync(cancellationToken);
            return rows.Select(t =>
            {
                ApiTokenView v = ToView(t, now);
                return new AdminApiTokenView
                {
                    Id = v.Id, Name = v.Name, Display = v.Display, Hint = v.Hint, CreatedAt = v.CreatedAt, ExpiresAt = v.ExpiresAt,
                    LastUsedAt = v.LastUsedAt, RevokedAt = v.RevokedAt, Status = v.Status,
                    UserId = t.UserId, UserName = t.User?.UserName,
                };
            }).ToList();
        }

        public async Task<ApiTokenSettingsView> GetSettingsAsync(CancellationToken cancellationToken = default)
        {
            ApiTokenSettings row = await dbContext.ApiTokenSettings.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == ApiTokenSettings.SingletonId, cancellationToken) ?? new ApiTokenSettings();
            return ToSettingsView(row);
        }

        private static ApiTokenSettingsView ToSettingsView(ApiTokenSettings s) => new()
        {
            TokenLength = Math.Clamp(s.TokenLength, ApiTokenSettings.MinTokenLength, ApiTokenSettings.MaxTokenLength),
            MaxExpiryDays = Math.Clamp(s.MaxExpiryDays, 1, ApiTokenSettings.HardMaxExpiryDays),
            DefaultExpiryDays = Math.Clamp(s.DefaultExpiryDays, 1, ApiTokenSettings.HardMaxExpiryDays),
        };

        public async Task<ApiTokenSettingsResult> UpdateSettingsAsync(ApiTokenSettingsInput input, CancellationToken cancellationToken = default)
        {
            var errors = new List<string>();
            if (input == null)
            {
                errors.Add("Request body is required.");
            }
            else
            {
                if (input.TokenLength < ApiTokenSettings.MinTokenLength || input.TokenLength > ApiTokenSettings.MaxTokenLength)
                {
                    errors.Add($"Token length must be between {ApiTokenSettings.MinTokenLength} and {ApiTokenSettings.MaxTokenLength} characters.");
                }

                if (input.MaxExpiryDays < 1 || input.MaxExpiryDays > ApiTokenSettings.HardMaxExpiryDays)
                {
                    errors.Add($"Maximum lifetime must be between 1 and {ApiTokenSettings.HardMaxExpiryDays} days.");
                }

                if (input.DefaultExpiryDays < 1 || input.DefaultExpiryDays > input.MaxExpiryDays)
                {
                    errors.Add("Default lifetime must be between 1 day and the maximum lifetime.");
                }
            }

            if (errors.Count > 0)
            {
                return new ApiTokenSettingsResult { Errors = errors };
            }

            ApiTokenSettings row = await dbContext.ApiTokenSettings.SingleOrDefaultAsync(s => s.Id == ApiTokenSettings.SingletonId, cancellationToken);
            ApiTokenSettingsView before = ToSettingsView(row ?? new ApiTokenSettings());
            if (row == null)
            {
                row = new ApiTokenSettings();
                dbContext.ApiTokenSettings.Add(row);
            }

            row.TokenLength = input.TokenLength;
            row.DefaultExpiryDays = input.DefaultExpiryDays;
            row.MaxExpiryDays = input.MaxExpiryDays;
            row.UpdatedAt = UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);

            await audit.RecordAsync(new AuditEntry(AuditActions.ApiTokenSettingsUpdated)
                .Target(AuditTargets.Settings, null, "API tokens")
                .With("charCount", $"{before.TokenLength} -> {row.TokenLength}")
                .With("defaultDays", $"{before.DefaultExpiryDays} -> {row.DefaultExpiryDays}")
                .With("maxDays", $"{before.MaxExpiryDays} -> {row.MaxExpiryDays}"), cancellationToken);
            return new ApiTokenSettingsResult { Settings = ToSettingsView(row) };
        }

        public async Task<int?> RevokeAllAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            AppUser user = await dbContext.AppUsers.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            if (user == null)
            {
                return null;
            }

            DateTime now = UtcNow;
            List<ApiToken> active = await dbContext.ApiTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync(cancellationToken);
            foreach (ApiToken t in active)
            {
                t.RevokedAt = now;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            foreach (ApiToken t in active)
            {
                await audit.RecordAsync(new AuditEntry(AuditActions.ApiTokenRevoked)
                    .Target(AuditTargets.ApiToken, t.Id, t.Name)
                    .With("userId", userId)
                    .With("userName", user.UserName)
                    .With("prefix", t.TokenPrefix)
                    .With("byAdministrator", true)
                    .With("reset", true), cancellationToken);
            }

            await audit.RecordAsync(new AuditEntry(AuditActions.ApiTokenReset)
                .Target(AuditTargets.User, userId, user.UserName)
                .With("count", active.Count), cancellationToken);
            return active.Count;
        }

        public async Task<bool> RevokeAsync(Guid userId, Guid tokenId, bool byAdministrator, CancellationToken cancellationToken = default)
        {
            ApiToken token = await dbContext.ApiTokens.Include(t => t.User)
                .SingleOrDefaultAsync(t => t.Id == tokenId && t.UserId == userId, cancellationToken);
            if (token == null)
            {
                return false;
            }

            if (token.RevokedAt == null)
            {
                token.RevokedAt = UtcNow;
                await dbContext.SaveChangesAsync(cancellationToken);
                await audit.RecordAsync(new AuditEntry(AuditActions.ApiTokenRevoked)
                    .Target(AuditTargets.ApiToken, token.Id, token.Name)
                    .With("userId", token.UserId)
                    .With("userName", token.User?.UserName)
                    .With("prefix", token.TokenPrefix)
                    .With("byAdministrator", byAdministrator), cancellationToken);
            }

            return true;
        }

        public async Task<ApiTokenValidation> ValidateAsync(string token, CancellationToken cancellationToken = default)
        {
            var failed = new ApiTokenValidation();
            if (!ApiTokenFormat.TryParse(token, out _))
            {
                return failed;
            }

            string hash = ApiTokenFormat.Hash(token);
            ApiToken row = await dbContext.ApiTokens.AsNoTracking().Include(t => t.User).ThenInclude(u => u.Role)
                .SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
            if (row == null)
            {
                // Nieznany token: bez audytu (inaczej każdy mógłby zapełnić dziennik), tylko 401.
                return failed;
            }

            DateTime now = UtcNow;
            AppUser user = row.User;
            string reason = row.RevokedAt != null ? "revoked"
                : row.ExpiresAt.HasValue && row.ExpiresAt.Value <= now ? "expired"
                : user == null || !user.IsEnabled || string.IsNullOrEmpty(user.PasswordHash) ? "user_disabled"
                : user.LockoutEnd.HasValue && user.LockoutEnd.Value > now ? "user_locked_out"
                : null;

            if (reason != null)
            {
                await AuditDeniedAsync(row, reason, now, cancellationToken);
                return failed;
            }

            user.GroupGrants = await UserGroupPermissions.LoadAsync(dbContext, user.Id, cancellationToken);

            if (row.LastUsedAt == null || now - row.LastUsedAt.Value >= TouchInterval)
            {
                await dbContext.ApiTokens.Where(t => t.Id == row.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, now), cancellationToken);
            }

            return new ApiTokenValidation { User = user, TokenId = row.Id };
        }

        private async Task AuditDeniedAsync(ApiToken row, string reason, DateTime now, CancellationToken cancellationToken)
        {
            var key = (row.Id, reason);
            if (LastDeniedAudit.TryGetValue(key, out DateTime last) && now - last < DeniedAuditInterval && now >= last)
            {
                return;
            }

            LastDeniedAudit[key] = now;
            await audit.RecordAsync(new AuditEntry(AuditActions.ApiTokenDenied, AuditOutcome.Denied)
                {
                    ActorUnknown = true,
                    Channel = AuditChannels.Api,
                }
                .Target(AuditTargets.ApiToken, row.Id, row.Name)
                .With("userId", row.UserId)
                .With("userName", row.User?.UserName)
                .With("prefix", row.TokenPrefix)
                .With("reason", reason), cancellationToken);
        }

        internal static ApiTokenView ToView(ApiToken t, DateTime now) => new()
        {
            Id = t.Id,
            Name = t.Name,
            Display = ApiTokenFormat.Display(t.TokenPrefix),
            Hint = t.Hint,
            CreatedAt = t.CreatedAt,
            ExpiresAt = t.ExpiresAt,
            LastUsedAt = t.LastUsedAt,
            RevokedAt = t.RevokedAt,
            Status = t.RevokedAt != null ? "revoked"
                : t.ExpiresAt.HasValue && t.ExpiresAt.Value <= now ? "expired"
                : "active",
        };
    }
}
