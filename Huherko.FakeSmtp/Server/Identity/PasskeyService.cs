using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Fido2NetLib.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>Parametry Relying Party dla jednego żądania: identyfikator RP, nazwa i dozwolone originy (ADR-076).</summary>
    public sealed record PasskeyRelyingParty(string RpId, string RpName, IReadOnlyCollection<string> Origins, bool RequireDeviceBound);

    /// <summary>
    /// Ustala RP ID i origin. Domyślnie z hosta żądania (passkey jest wtedy związany z nazwą, pod którą użytkownik wchodzi
    /// do panelu). Konfiguracja <c>Passkeys:RpId</c> i <c>Passkeys:Origins</c> (lista) przypina je na stałe, co pozwala na
    /// wiele nazw hosta pod jedną domeną nadrzędną. <c>Passkeys:RequireDeviceBound</c> (domyślnie włączone) odrzuca passkeys, które mogą być
    /// synchronizowane między urządzeniami (flaga BE authenticatora); <c>false</c> je dopuszcza.
    /// </summary>
    public static class PasskeyRelyingPartyResolver
    {
        /// <summary>Domyślnie (decyzja właściciela) tylko passkeys związane z urządzeniem; wyłącza to jawne <c>Passkeys:RequireDeviceBound=false</c>.</summary>
        public static bool DeviceBoundOnly(IConfiguration configuration) =>
            !string.Equals(configuration?["Passkeys:RequireDeviceBound"]?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

        public static PasskeyRelyingParty Resolve(IConfiguration configuration, HttpRequest request)
        {
            string rpId = configuration?["Passkeys:RpId"];
            if (string.IsNullOrWhiteSpace(rpId))
            {
                rpId = request.Host.Host;
            }

            List<string> origins = configuration?.GetSection("Passkeys:Origins").GetChildren()
                .Select(c => c.Value?.Trim()).Where(v => !string.IsNullOrEmpty(v)).ToList() ?? new List<string>();
            if (origins.Count == 0)
            {
                origins.Add(request.Scheme + "://" + request.Host.ToUriComponent());
            }

            string name = configuration?["Passkeys:RpName"];
            bool deviceBound = DeviceBoundOnly(configuration);
            return new PasskeyRelyingParty(rpId.Trim(), string.IsNullOrWhiteSpace(name) ? ProductBranding.ProductName : name.Trim(),
                origins, deviceBound);
        }
    }

    public sealed class PasskeyView
    {
        public Guid Id { get; init; }
        public string Name { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime? LastUsedAt { get; init; }

        /// <summary>The passkey can be synchronised between devices (BE). False = bound to one device.</summary>
        public bool Synced { get; init; }
        public string Transports { get; init; }
    }

    public sealed class PasskeyChallenge
    {
        /// <summary>Jednorazowy identyfikator wyzwania; klient odsyła go z odpowiedzią authenticatora.</summary>
        public string Ticket { get; init; }

        /// <summary>Opcje WebAuthn (JSON w formacie biblioteki: wartości binarne jako base64url).</summary>
        public string OptionsJson { get; init; }
    }

    public enum PasskeyOutcome
    {
        Succeeded,
        NotEligible,
        InvalidName,
        InvalidResponse,
        NotFound,
        LastPasskeyRequired,
    }

    public sealed class PasskeyResult
    {
        public PasskeyOutcome Outcome { get; init; }
        public string Error { get; init; }
        public PasskeyView Passkey { get; init; }
        public AppUser User { get; init; }
        public bool Succeeded => Outcome == PasskeyOutcome.Succeeded;
    }

    /// <summary>ADR-078: odczyt globalnego wymagania passkey (brak wiersza = wyłączone).</summary>
    public static class PasskeySettingsReader
    {
        public static Task<bool> IsGlobalRequiredAsync(FakeSmtpDbContext dbContext, CancellationToken cancellationToken = default) =>
            dbContext.PasskeySettings.AsNoTracking().Where(s => s.Id == PasskeySettings.SingletonId)
                .Select(s => s.RequireForAllLocalUsers).SingleOrDefaultAsync(cancellationToken);
    }

    public sealed class PasskeySettingsView
    {
        /// <summary>A passkey is required from all local accounts with the role User (globally).</summary>
        public bool RequireForAllLocalUsers { get; init; }

        /// <summary>Read only: the server accepts only device-bound passkeys (Passkeys:RequireDeviceBound).</summary>
        public bool DeviceBoundOnly { get; init; }

        /// <summary>Local accounts with the role User (enabled) to which the global requirement applies.</summary>
        public int LocalUsers { get; init; }

        /// <summary>
        /// Of these, accounts without any usable passkey (they see the registration page at the next sign-in).
        /// </summary>
        public int UsersWithoutPasskey { get; init; }

        /// <summary>Accounts with their own requirement flag (independent of the global one).</summary>
        public int UsersRequiredIndividually { get; init; }

        public int SessionsEnded { get; init; }
    }

    /// <summary>Krótkotrwały magazyn wyzwań WebAuthn w pamięci procesu (jednorazowe, wygasają po kilku minutach).</summary>
    public sealed class PasskeyCeremonyStore
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

        public sealed record Entry(Guid UserId, string OptionsJson, DateTime ExpiresAt);

        private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
        private readonly TimeProvider clock;

        public PasskeyCeremonyStore(TimeProvider clock = null)
        {
            this.clock = clock ?? TimeProvider.System;
        }

        public int Count => entries.Count;

        public string Put(Guid userId, string optionsJson) => Put(Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), userId, optionsJson);

        public string Put(string key, Guid userId, string optionsJson)
        {
            DateTime now = clock.GetUtcNow().UtcDateTime;
            foreach (var expired in entries.Where(e => e.Value.ExpiresAt < now).Select(e => e.Key).ToList())
            {
                entries.TryRemove(expired, out _);
            }

            entries[key] = new Entry(userId, optionsJson, now + Lifetime);
            return key;
        }

        /// <summary>Pobiera i usuwa wpis (jedna próba na wyzwanie). Zwraca null, gdy brak albo wygasł.</summary>
        public Entry Take(string key)
        {
            if (string.IsNullOrEmpty(key) || !entries.TryRemove(key, out Entry entry))
            {
                return null;
            }

            return entry.ExpiresAt < clock.GetUtcNow().UtcDateTime ? null : entry;
        }
    }

    public interface IPasskeyService
    {
        /// <summary>Konto kwalifikuje się do passkeys: lokalne (ma hasło), włączone, nie administrator.</summary>
        Task<bool> IsEligibleAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<PasskeyView>> ListAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Opcje rejestracji nowego passkey; null, gdy konto się nie kwalifikuje.</summary>
        Task<string> BeginRegistrationAsync(Guid userId, PasskeyRelyingParty rp, CancellationToken cancellationToken = default);

        Task<PasskeyResult> CompleteRegistrationAsync(Guid userId, PasskeyRelyingParty rp, string name, string responseJson,
            CancellationToken cancellationToken = default);

        /// <summary>Wyzwanie logowania po poprawnym haśle (konto musi mieć co najmniej jeden passkey).</summary>
        Task<PasskeyChallenge> BeginLoginAsync(Guid userId, PasskeyRelyingParty rp, CancellationToken cancellationToken = default);

        /// <summary>Weryfikuje odpowiedź authenticatora; przy sukcesie zwraca konto z rolą (do wystawienia sesji).</summary>
        Task<PasskeyResult> CompleteLoginAsync(string ticket, PasskeyRelyingParty rp, string responseJson,
            CancellationToken cancellationToken = default);

        /// <summary>Własne usunięcie; gdy passkey jest wymagany, ostatniego nie można usunąć.</summary>
        Task<PasskeyResult> RemoveAsync(Guid userId, Guid passkeyId, CancellationToken cancellationToken = default);

        Task<PasskeySettingsView> GetSettingsAsync(bool deviceBoundOnly, CancellationToken cancellationToken = default);

        /// <summary>Ustawia wymaganie globalne. Włączenie kończy sesje kont, których dotyczy (muszą zalogować się z passkey).</summary>
        Task<PasskeySettingsView> UpdateSettingsAsync(Guid actorId, bool requireForAllLocalUsers, bool deviceBoundOnly,
            CancellationToken cancellationToken = default);

        /// <summary>Administrator: usuwa wszystkie passkeys konta (odzyskanie dostępu). Zwraca liczbę usuniętych.</summary>
        Task<int> ResetAsync(Guid actorId, Guid userId, CancellationToken cancellationToken = default);
    }

    public class PasskeyService : IPasskeyService
    {
        public const int MaxPasskeysPerUser = 10;
        public const int MaxNameLength = 100;

        private readonly FakeSmtpDbContext dbContext;
        private readonly PasskeyCeremonyStore store;
        private readonly IAuditLog audit;
        private readonly TimeProvider clock;
        private readonly ILogger<PasskeyService> logger;

        public PasskeyService(FakeSmtpDbContext dbContext, PasskeyCeremonyStore store, IAuditLog audit = null,
            TimeProvider clock = null, ILogger<PasskeyService> logger = null)
        {
            this.dbContext = dbContext;
            this.store = store;
            this.audit = audit ?? NullAuditLog.Instance;
            this.clock = clock ?? TimeProvider.System;
            this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<PasskeyService>.Instance;
        }

        private static Fido2 CreateFido2(PasskeyRelyingParty rp)
        {
            var config = new Fido2Configuration
            {
                RPID = rp.RpId,
                RPName = rp.RpName,
                Origins = new HashSet<string>(rp.Origins, StringComparer.OrdinalIgnoreCase),
                TimestampDriftTolerance = 300000,
            };
            if (rp.RequireDeviceBound)
            {
                config.BackupEligibleCredentialPolicy = Fido2Configuration.CredentialBackupPolicy.Disallowed;
            }

            return new Fido2(config);
        }

        private static bool Eligible(AppUser user) =>
            user != null && user.IsEnabled && !user.IsAdministrator && !string.IsNullOrEmpty(user.PasswordHash);

        private async Task<AppUser> LoadUserAsync(Guid userId, CancellationToken ct)
        {
            AppUser user = await dbContext.AppUsers.Include(u => u.Role).SingleOrDefaultAsync(u => u.Id == userId, ct);
            if (user != null)
            {
                user.GlobalPasskeyRequired = await PasskeySettingsReader.IsGlobalRequiredAsync(dbContext, ct);
            }

            return user;
        }

        public async Task<PasskeySettingsView> GetSettingsAsync(bool deviceBoundOnly, CancellationToken cancellationToken = default) =>
            await BuildViewAsync(deviceBoundOnly, 0, cancellationToken);

        private async Task<PasskeySettingsView> BuildViewAsync(bool deviceBoundOnly, int sessionsEnded, CancellationToken ct)
        {
            bool global = await PasskeySettingsReader.IsGlobalRequiredAsync(dbContext, ct);
            var locals = dbContext.AppUsers.AsNoTracking()
                .Where(u => u.IsEnabled && u.RoleId != Role.AdministratorId && u.PasswordHash != null && u.PasswordHash != "");
            int total = await locals.CountAsync(ct);
            int individual = await locals.CountAsync(u => u.PasskeyRequired, ct);
            int without = await locals.CountAsync(u => (global || u.PasskeyRequired)
                && !dbContext.UserPasskeys.Any(k => k.UserId == u.Id && (!deviceBoundOnly || !k.IsBackupEligible)), ct);
            return new PasskeySettingsView
            {
                RequireForAllLocalUsers = global,
                DeviceBoundOnly = deviceBoundOnly,
                LocalUsers = total,
                UsersRequiredIndividually = individual,
                UsersWithoutPasskey = without,
                SessionsEnded = sessionsEnded,
            };
        }

        public async Task<PasskeySettingsView> UpdateSettingsAsync(Guid actorId, bool requireForAllLocalUsers, bool deviceBoundOnly,
            CancellationToken cancellationToken = default)
        {
            bool before = await PasskeySettingsReader.IsGlobalRequiredAsync(dbContext, cancellationToken);
            int ended = 0;
            if (before != requireForAllLocalUsers)
            {
                PasskeySettings row = await dbContext.PasskeySettings.SingleOrDefaultAsync(s => s.Id == PasskeySettings.SingletonId, cancellationToken);
                if (row == null)
                {
                    row = new PasskeySettings();
                    dbContext.PasskeySettings.Add(row);
                }

                row.RequireForAllLocalUsers = requireForAllLocalUsers;
                row.UpdatedAt = clock.GetUtcNow().UtcDateTime;
                if (requireForAllLocalUsers)
                {
                    // Otwarte sesje powstały bez passkey, więc kończymy je; następne logowanie przejdzie przez drugi krok albo rejestrację.
                    DateTime now = row.UpdatedAt;
                    List<Guid> ids = await dbContext.AppUsers.Where(u => u.RoleId != Role.AdministratorId && u.PasswordHash != null && u.PasswordHash != "")
                        .Select(u => u.Id).ToListAsync(cancellationToken);
                    List<WebSession> sessions = await dbContext.WebSessions.Where(s => s.RevokedAt == null && ids.Contains(s.UserId)).ToListAsync(cancellationToken);
                    foreach (WebSession s in sessions)
                    {
                        s.RevokedAt = now;
                    }

                    ended = sessions.Count;
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                await audit.RecordAsync(new AuditEntry(AuditActions.PasskeySettingsUpdated)
                    .Actor(actorId == Guid.Empty ? null : actorId, null)
                    .Target(AuditTargets.Settings, null, "Passkeys")
                    .With("requireForAllLocalUsers", requireForAllLocalUsers)
                    .With("sessionsEnded", ended));
            }

            return await BuildViewAsync(deviceBoundOnly, ended, cancellationToken);
        }

        public async Task<bool> IsEligibleAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Eligible(await LoadUserAsync(userId, cancellationToken));

        public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default) =>
            dbContext.UserPasskeys.CountAsync(k => k.UserId == userId, cancellationToken);

        public async Task<IReadOnlyList<PasskeyView>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var rows = await dbContext.UserPasskeys.AsNoTracking().Where(k => k.UserId == userId)
                .OrderBy(k => k.CreatedAt).ToListAsync(cancellationToken);
            return rows.Select(ToView).ToList();
        }

        private static PasskeyView ToView(UserPasskey k) => new()
        {
            Id = k.Id,
            Name = k.Name,
            CreatedAt = k.CreatedAt,
            LastUsedAt = k.LastUsedAt,
            Synced = k.IsBackupEligible,
            Transports = k.Transports,
        };

        private static byte[] UserHandle(Guid userId) => userId.ToByteArray();

        public async Task<string> BeginRegistrationAsync(Guid userId, PasskeyRelyingParty rp, CancellationToken cancellationToken = default)
        {
            AppUser user = await LoadUserAsync(userId, cancellationToken);
            if (!Eligible(user))
            {
                return null;
            }

            List<PublicKeyCredentialDescriptor> existing = (await dbContext.UserPasskeys.AsNoTracking()
                .Where(k => k.UserId == userId).Select(k => k.CredentialId).ToListAsync(cancellationToken))
                .Select(id => new PublicKeyCredentialDescriptor(id)).ToList();

            CredentialCreateOptions options = CreateFido2(rp).RequestNewCredential(new RequestNewCredentialParams
            {
                User = new Fido2User { Id = UserHandle(user.Id), Name = user.UserName, DisplayName = user.DisplayName ?? user.UserName },
                ExcludeCredentials = existing,
                // Weryfikacja użytkownika (PIN/biometria) jest zawsze wymagana; typ authenticatora jest dowolny
                // (Windows Hello, Microsoft Authenticator, menedżer haseł, klucz sprzętowy).
                AuthenticatorSelection = new AuthenticatorSelection
                {
                    ResidentKey = ResidentKeyRequirement.Preferred,
                    UserVerification = UserVerificationRequirement.Required,
                },
                AttestationPreference = AttestationConveyancePreference.None,
            });

            string json = options.ToJson();
            store.Put(StoreKey(userId), userId, json);
            return json;
        }

        public async Task<PasskeyResult> CompleteRegistrationAsync(Guid userId, PasskeyRelyingParty rp, string name, string responseJson,
            CancellationToken cancellationToken = default)
        {
            AppUser user = await LoadUserAsync(userId, cancellationToken);
            if (!Eligible(user))
            {
                return new PasskeyResult { Outcome = PasskeyOutcome.NotEligible, Error = "Passkeys are available only for local non-administrator accounts." };
            }

            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
            {
                return new PasskeyResult { Outcome = PasskeyOutcome.InvalidName, Error = $"Give the passkey a name (up to {MaxNameLength} characters)." };
            }

            if (await dbContext.UserPasskeys.CountAsync(k => k.UserId == userId, cancellationToken) >= MaxPasskeysPerUser)
            {
                return new PasskeyResult { Outcome = PasskeyOutcome.InvalidResponse, Error = $"At most {MaxPasskeysPerUser} passkeys per account." };
            }

            // Opcje są jednorazowe: pobranie usuwa je z magazynu, więc kolejna próba wymaga nowego wyzwania.
            PasskeyCeremonyStore.Entry pending = store.Take(StoreKey(userId));
            try
            {
                if (pending == null || pending.UserId != userId)
                {
                    throw new InvalidOperationException("No pending registration.");
                }

                CredentialCreateOptions options = CredentialCreateOptions.FromJson(pending.OptionsJson);
                AuthenticatorAttestationRawResponse response = JsonSerializer.Deserialize<AuthenticatorAttestationRawResponse>(responseJson);
                RegisteredPublicKeyCredential credential = await CreateFido2(rp).MakeNewCredentialAsync(new MakeNewCredentialParams
                {
                    AttestationResponse = response,
                    OriginalOptions = options,
                    IsCredentialIdUniqueToUserCallback = (_, _) => Task.FromResult(true),
                }, cancellationToken);

                // Unikalność identyfikatora w całej bazie pilnuje indeks; sprawdzamy też tu, aby zwrócić czytelny błąd.
                byte[] credentialId = credential.Id;
                if (await dbContext.UserPasskeys.AnyAsync(k => k.CredentialId == credentialId, cancellationToken))
                {
                    throw new InvalidOperationException("Credential already registered.");
                }

                var row = new UserPasskey
                {
                    UserId = userId,
                    CredentialId = credentialId,
                    PublicKey = credential.PublicKey,
                    SignCount = credential.SignCount,
                    Name = name,
                    AaGuid = credential.AaGuid,
                    Transports = credential.Transports == null ? null
                        : string.Join(",", credential.Transports.Select(t => t.ToString().ToLowerInvariant())),
                    IsBackupEligible = credential.IsBackupEligible,
                    IsBackedUp = credential.IsBackedUp,
                    CreatedAt = clock.GetUtcNow().UtcDateTime,
                };
                dbContext.UserPasskeys.Add(row);
                await dbContext.SaveChangesAsync(cancellationToken);

                await audit.RecordAsync(Self(AuditActions.PasskeyRegistered, AuditOutcome.Success, user)
                    .With("name", name).With("synced", row.IsBackupEligible));
                return new PasskeyResult { Outcome = PasskeyOutcome.Succeeded, Passkey = ToView(row), User = user };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Passkey registration failed for account {UserId}: {Reason}", userId, ex.Message);
                await audit.RecordAsync(Self(AuditActions.PasskeyRegistrationFailed, AuditOutcome.Failure, user)
                    .With("reason", ex is Fido2VerificationException ? "verification_failed" : "invalid_response"));
                return new PasskeyResult
                {
                    Outcome = PasskeyOutcome.InvalidResponse,
                    Error = rp.RequireDeviceBound
                        ? "The passkey could not be verified. This server accepts only device-bound passkeys (for example Windows Hello, Microsoft Authenticator on this phone or a security key), not passkeys synced between devices (iCloud Keychain, Google Password Manager, most password managers). Choose a device-bound option and try again."
                        : "The passkey could not be verified. Try again.",
                };
            }
        }

        private static string StoreKey(Guid userId) => "reg:" + userId.ToString("N");

        public async Task<PasskeyChallenge> BeginLoginAsync(Guid userId, PasskeyRelyingParty rp, CancellationToken cancellationToken = default)
        {
            // Przy trybie „tylko device-bound” dawniej zarejestrowane passkeys synchronizowane nie służą już do logowania.
            bool boundOnly = rp.RequireDeviceBound;
            List<PublicKeyCredentialDescriptor> allowed = (await dbContext.UserPasskeys.AsNoTracking()
                .Where(k => k.UserId == userId && (!boundOnly || !k.IsBackupEligible)).Select(k => k.CredentialId).ToListAsync(cancellationToken))
                .Select(id => new PublicKeyCredentialDescriptor(id)).ToList();
            if (allowed.Count == 0)
            {
                return null;
            }

            AssertionOptions options = CreateFido2(rp).GetAssertionOptions(new GetAssertionOptionsParams
            {
                AllowedCredentials = allowed,
                UserVerification = UserVerificationRequirement.Required,
            });
            string json = options.ToJson();
            return new PasskeyChallenge { Ticket = store.Put(userId, json), OptionsJson = json };
        }

        public async Task<PasskeyResult> CompleteLoginAsync(string ticket, PasskeyRelyingParty rp, string responseJson,
            CancellationToken cancellationToken = default)
        {
            PasskeyCeremonyStore.Entry pending = store.Take(ticket);
            if (pending == null)
            {
                await audit.RecordAsync(new AuditEntry(AuditActions.PasskeyLoginFailed, AuditOutcome.Failure) { ActorUnknown = true }
                    .With("reason", "ticket_expired"));
                return new PasskeyResult { Outcome = PasskeyOutcome.InvalidResponse, Error = "Passkey sign-in expired. Sign in again." };
            }

            AppUser user = await LoadUserAsync(pending.UserId, cancellationToken);
            try
            {
                if (user == null || !user.IsEnabled)
                {
                    throw new InvalidOperationException("Account not available.");
                }

                AssertionOptions options = AssertionOptions.FromJson(pending.OptionsJson);
                AuthenticatorAssertionRawResponse response = JsonSerializer.Deserialize(responseJson,
                    FidoModelSerializerContext.Default.AuthenticatorAssertionRawResponse);
                byte[] rawId = response.RawId;
                UserPasskey stored = await dbContext.UserPasskeys.SingleOrDefaultAsync(k => k.CredentialId == rawId, cancellationToken);
                if (stored == null || stored.UserId != user.Id || (rp.RequireDeviceBound && stored.IsBackupEligible))
                {
                    throw new InvalidOperationException("Unknown credential.");
                }

                byte[] handle = response.Response?.UserHandle;
                if (handle != null && handle.Length > 0 && !handle.AsSpan().SequenceEqual(UserHandle(user.Id)))
                {
                    throw new InvalidOperationException("User handle mismatch.");
                }

                VerifyAssertionResult result = await CreateFido2(rp).MakeAssertionAsync(new MakeAssertionParams
                {
                    AssertionResponse = response,
                    OriginalOptions = options,
                    StoredPublicKey = stored.PublicKey,
                    StoredSignatureCounter = (uint)stored.SignCount,
                    IsUserHandleOwnerOfCredentialIdCallback = (_, _) => Task.FromResult(true),
                }, cancellationToken);

                stored.SignCount = result.SignCount;
                stored.IsBackedUp = result.IsBackedUp;
                stored.LastUsedAt = clock.GetUtcNow().UtcDateTime;
                await dbContext.SaveChangesAsync(cancellationToken);

                await audit.RecordAsync(new AuditEntry(AuditActions.PasskeyLoginSucceeded)
                    .Actor(user.Id, user.UserName).Target(AuditTargets.User, user.Id, user.UserName).With("name", stored.Name));
                return new PasskeyResult { Outcome = PasskeyOutcome.Succeeded, User = user };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Passkey sign-in failed for account {UserId}: {Reason}", pending.UserId, ex.Message);
                var entry = new AuditEntry(AuditActions.PasskeyLoginFailed, AuditOutcome.Failure) { ActorUnknown = true }
                    .With("reason", ex is Fido2VerificationException ? "verification_failed" : "invalid_response");
                if (user != null)
                {
                    entry.Target(AuditTargets.User, user.Id, user.UserName);
                }

                await audit.RecordAsync(entry);
                return new PasskeyResult { Outcome = PasskeyOutcome.InvalidResponse, Error = "Passkey verification failed." };
            }
        }

        public async Task<PasskeyResult> RemoveAsync(Guid userId, Guid passkeyId, CancellationToken cancellationToken = default)
        {
            AppUser user = await LoadUserAsync(userId, cancellationToken);
            UserPasskey row = await dbContext.UserPasskeys.SingleOrDefaultAsync(k => k.Id == passkeyId && k.UserId == userId, cancellationToken);
            if (user == null || row == null)
            {
                return new PasskeyResult { Outcome = PasskeyOutcome.NotFound, Error = "Passkey not found." };
            }

            if (user.PasskeyEnforced && await dbContext.UserPasskeys.CountAsync(k => k.UserId == userId, cancellationToken) <= 1)
            {
                return new PasskeyResult
                {
                    Outcome = PasskeyOutcome.LastPasskeyRequired,
                    Error = "A passkey is required for this account. Add another passkey first, or ask an administrator to change the requirement.",
                };
            }

            dbContext.UserPasskeys.Remove(row);
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(Self(AuditActions.PasskeyRemoved, AuditOutcome.Success, user).With("name", row.Name));
            return new PasskeyResult { Outcome = PasskeyOutcome.Succeeded };
        }

        public async Task<int> ResetAsync(Guid actorId, Guid userId, CancellationToken cancellationToken = default)
        {
            AppUser user = await dbContext.AppUsers.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            if (user == null)
            {
                return 0;
            }

            List<UserPasskey> rows = await dbContext.UserPasskeys.Where(k => k.UserId == userId).ToListAsync(cancellationToken);
            if (rows.Count == 0)
            {
                return 0;
            }

            dbContext.UserPasskeys.RemoveRange(rows);
            // Nowy SecurityStamp kończy otwarte sesje konta, więc po resecie logowanie zaczyna się od nowa.
            user.SecurityStamp = AppUser.NewSecurityStamp();
            user.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.PasskeyReset).Actor(actorId == Guid.Empty ? null : actorId, null)
                .Target(AuditTargets.User, user.Id, user.UserName).With("removed", rows.Count));
            return rows.Count;
        }

        private static AuditEntry Self(string action, AuditOutcome outcome, AppUser user) =>
            new AuditEntry(action, outcome).Actor(user.Id, user.UserName).Target(AuditTargets.User, user.Id, user.UserName);
    }
}
