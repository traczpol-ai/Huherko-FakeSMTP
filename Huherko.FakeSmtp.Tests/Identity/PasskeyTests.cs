using System;
using System.Collections.Generic;
using System.Formats.Cbor;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>
    /// ADR-076: passkeys (WebAuthn) jako drugi składnik kont lokalnych. Pełna ceremonia rejestracji i logowania z
    /// programowym authenticatorem (klucz ECDSA P-256, attestation "none"), więc sprawdza także zgodność z Fido2NetLib.
    /// </summary>
    public class PasskeyTests : IDisposable
    {
        private const string Origin = "https://mail.example.test";
        private static readonly PasskeyRelyingParty Rp = new("mail.example.test", "Test", new[] { Origin }, false);
        private static readonly PasskeyRelyingParty BoundRp = new("mail.example.test", "Test", new[] { Origin }, true);

        private readonly AclWorld world = new AclWorld();
        private readonly PasskeyCeremonyStore store = new PasskeyCeremonyStore();

        public void Dispose() => world.Dispose();

        private PasskeyService Service() => new PasskeyService(world.NewContext(), store, world.AuditLogFor());

        private AppUser User(string name = "alice", int role = Role.UserId, bool required = false)
        {
            var user = world.CreateUser(name, role);
            world.SetPassword(user.Id, AccountServiceTests.Password);
            if (required)
            {
                world.UpdateUser(user.Id, u => u.PasskeyRequired = true);
            }

            return world.NewContext().AppUsers.Single(u => u.Id == user.Id);
        }

        /// <summary>Programowy authenticator: jeden klucz P-256 i identyfikator poświadczenia.</summary>
        private sealed class SoftwareAuthenticator
        {
            private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(32);
            public uint Counter { get; set; }

            private static string B64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

            private static byte[] FromB64(string value)
            {
                string s = value.Replace('-', '+').Replace('_', '/');
                return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
            }

            private static byte[] ClientData(string type, string challenge, string origin) =>
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["type"] = type,
                    ["challenge"] = challenge,
                    ["origin"] = origin,
                    ["crossOrigin"] = false,
                }));

            private byte[] CoseKey()
            {
                ECParameters p = key.ExportParameters(false);
                var w = new CborWriter(CborConformanceMode.Lax);
                w.WriteStartMap(5);
                w.WriteInt32(1); w.WriteInt32(2);
                w.WriteInt32(3); w.WriteInt32(-7);
                w.WriteInt32(-1); w.WriteInt32(1);
                w.WriteInt32(-2); w.WriteByteString(p.Q.X);
                w.WriteInt32(-3); w.WriteByteString(p.Q.Y);
                w.WriteEndMap();
                return w.Encode();
            }

            private static byte[] RpIdHash(string rpId) => SHA256.HashData(Encoding.UTF8.GetBytes(rpId));

            public string Register(string optionsJson, string origin = Origin, bool userVerified = true, bool backupEligible = false)
            {
                using JsonDocument options = JsonDocument.Parse(optionsJson);
                string challenge = options.RootElement.GetProperty("challenge").GetString();
                string rpId = options.RootElement.GetProperty("rp").GetProperty("id").GetString();
                byte[] clientData = ClientData("webauthn.create", challenge, origin);

                byte[] cose = CoseKey();
                var authData = new List<byte>();
                authData.AddRange(RpIdHash(rpId));
                authData.Add((byte)(0x01 | 0x40 | (userVerified ? 0x04 : 0) | (backupEligible ? 0x08 : 0)));
                authData.AddRange(new byte[] { 0, 0, 0, 0 });
                authData.AddRange(new byte[16]);
                authData.Add(0);
                authData.Add((byte)CredentialId.Length);
                authData.AddRange(CredentialId);
                authData.AddRange(cose);

                var w = new CborWriter(CborConformanceMode.Lax);
                w.WriteStartMap(3);
                w.WriteTextString("fmt"); w.WriteTextString("none");
                w.WriteTextString("attStmt"); w.WriteStartMap(0); w.WriteEndMap();
                w.WriteTextString("authData"); w.WriteByteString(authData.ToArray());
                w.WriteEndMap();

                return JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["id"] = B64(CredentialId),
                    ["rawId"] = B64(CredentialId),
                    ["type"] = "public-key",
                    ["clientExtensionResults"] = new Dictionary<string, object>(),
                    ["response"] = new Dictionary<string, object>
                    {
                        ["attestationObject"] = B64(w.Encode()),
                        ["clientDataJSON"] = B64(clientData),
                        ["transports"] = new[] { "internal" },
                    },
                });
            }

            public string Assert(string optionsJson, string origin = Origin, byte[] userHandle = null, bool backupEligible = false)
            {
                using JsonDocument options = JsonDocument.Parse(optionsJson);
                string challenge = options.RootElement.GetProperty("challenge").GetString();
                string rpId = options.RootElement.GetProperty("rpId").GetString();
                byte[] clientData = ClientData("webauthn.get", challenge, origin);

                Counter++;
                var authData = new List<byte>();
                authData.AddRange(RpIdHash(rpId));
                authData.Add((byte)(0x01 | 0x04 | (backupEligible ? 0x08 : 0)));
                authData.AddRange(new[] { (byte)(Counter >> 24), (byte)(Counter >> 16), (byte)(Counter >> 8), (byte)Counter });
                byte[] signed = authData.Concat(SHA256.HashData(clientData)).ToArray();
                byte[] signature = key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

                var response = new Dictionary<string, object>
                {
                    ["authenticatorData"] = B64(authData.ToArray()),
                    ["signature"] = B64(signature),
                    ["clientDataJSON"] = B64(clientData),
                };
                if (userHandle != null)
                {
                    response["userHandle"] = B64(userHandle);
                }

                return JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["id"] = B64(CredentialId),
                    ["rawId"] = B64(CredentialId),
                    ["type"] = "public-key",
                    ["clientExtensionResults"] = new Dictionary<string, object>(),
                    ["response"] = response,
                });
            }
        }

        private async Task<PasskeyView> RegisterAsync(AppUser user, SoftwareAuthenticator authenticator, string name = "Laptop")
        {
            string options = await Service().BeginRegistrationAsync(user.Id, Rp);
            options.Should().NotBeNull();
            var result = await Service().CompleteRegistrationAsync(user.Id, Rp, name, authenticator.Register(options));
            result.Succeeded.Should().BeTrue(result.Error);
            return result.Passkey;
        }

        [Fact]
        public async Task Registration_StoresPublicKeyOnly_AndRequiresUserVerification()
        {
            var alice = User();
            string options = await Service().BeginRegistrationAsync(alice.Id, Rp);
            using (JsonDocument doc = JsonDocument.Parse(options))
            {
                doc.RootElement.GetProperty("authenticatorSelection").GetProperty("userVerification").GetString().Should().Be("required");
                doc.RootElement.GetProperty("rp").GetProperty("id").GetString().Should().Be("mail.example.test");
                doc.RootElement.GetProperty("attestation").GetString().Should().Be("none");
            }

            var authenticator = new SoftwareAuthenticator();
            var view = (await Service().CompleteRegistrationAsync(alice.Id, Rp, " Windows Hello ", authenticator.Register(options))).Passkey;
            view.Name.Should().Be("Windows Hello");

            (await Service().CountAsync(alice.Id)).Should().Be(1);
            world.AuditEvents().Should().ContainSingle(e => e.Action == AuditActions.PasskeyRegistered);
        }

        [Fact]
        public async Task Registration_WithoutUserVerification_IsRejected_AndAudited()
        {
            var alice = User();
            string options = await Service().BeginRegistrationAsync(alice.Id, Rp);
            var result = await Service().CompleteRegistrationAsync(alice.Id, Rp, "No UV", new SoftwareAuthenticator().Register(options, userVerified: false));

            result.Succeeded.Should().BeFalse();
            (await Service().CountAsync(alice.Id)).Should().Be(0);
            world.AuditEvents().Should().ContainSingle(e => e.Action == AuditActions.PasskeyRegistrationFailed);
        }

        [Fact]
        public async Task Registration_FromAnotherOrigin_IsRejected()
        {
            var alice = User();
            string options = await Service().BeginRegistrationAsync(alice.Id, Rp);
            var result = await Service().CompleteRegistrationAsync(alice.Id, Rp, "Phish", new SoftwareAuthenticator().Register(options, "https://evil.example.test"));
            result.Succeeded.Should().BeFalse();
        }

        [Fact]
        public async Task Registration_OptionsAreSingleUse()
        {
            var alice = User();
            var authenticator = new SoftwareAuthenticator();
            string options = await Service().BeginRegistrationAsync(alice.Id, Rp);
            string response = authenticator.Register(options);
            (await Service().CompleteRegistrationAsync(alice.Id, Rp, "One", response)).Succeeded.Should().BeTrue();
            (await Service().CompleteRegistrationAsync(alice.Id, Rp, "Replay", response)).Succeeded.Should().BeFalse();
        }

        [Fact]
        public async Task AdministratorAndEntraAccounts_CannotRegisterPasskeys()
        {
            var admin = User("root", Role.AdministratorId);
            (await Service().BeginRegistrationAsync(admin.Id, Rp)).Should().BeNull();
            (await Service().IsEligibleAsync(admin.Id)).Should().BeFalse();

            var entra = world.CreateUser("entra.user");
            (await Service().BeginRegistrationAsync(entra.Id, Rp)).Should().BeNull("konto bez hasła (Entra) nie używa passkeys");
        }

        [Fact]
        public async Task Login_WithRegisteredPasskey_Succeeds_AndUpdatesCounterAndAudit()
        {
            var alice = User(required: true);
            var authenticator = new SoftwareAuthenticator();
            await RegisterAsync(alice, authenticator);

            PasskeyChallenge challenge = await Service().BeginLoginAsync(alice.Id, Rp);
            challenge.Should().NotBeNull();
            var result = await Service().CompleteLoginAsync(challenge.Ticket, Rp,
                authenticator.Assert(challenge.OptionsJson, userHandle: alice.Id.ToByteArray()));

            result.Succeeded.Should().BeTrue(result.Error);
            result.User.Id.Should().Be(alice.Id);
            using (var context = world.NewContext())
            {
                var row = context.UserPasskeys.Single();
                row.SignCount.Should().Be(1);
                row.LastUsedAt.Should().NotBeNull();
            }

            world.AuditEvents().Should().ContainSingle(e => e.Action == AuditActions.PasskeyLoginSucceeded);
        }

        [Fact]
        public async Task Login_TicketIsSingleUse_EvenAfterFailure()
        {
            var alice = User(required: true);
            var authenticator = new SoftwareAuthenticator();
            await RegisterAsync(alice, authenticator);
            PasskeyChallenge challenge = await Service().BeginLoginAsync(alice.Id, Rp);

            var bad = await Service().CompleteLoginAsync(challenge.Ticket, Rp, authenticator.Assert(challenge.OptionsJson, "https://evil.example.test"));
            bad.Succeeded.Should().BeFalse();

            var again = await Service().CompleteLoginAsync(challenge.Ticket, Rp, authenticator.Assert(challenge.OptionsJson));
            again.Succeeded.Should().BeFalse("wyzwanie jest jednorazowe");
            world.AuditEvents().Count(e => e.Action == AuditActions.PasskeyLoginFailed).Should().Be(2);
        }

        [Fact]
        public async Task Login_WithAnotherUsersPasskey_IsRejected()
        {
            var alice = User(required: true);
            var bob = User("bob", required: true);
            var aliceKey = new SoftwareAuthenticator();
            var bobKey = new SoftwareAuthenticator();
            await RegisterAsync(alice, aliceKey);
            await RegisterAsync(bob, bobKey);

            PasskeyChallenge challenge = await Service().BeginLoginAsync(alice.Id, Rp);
            var result = await Service().CompleteLoginAsync(challenge.Ticket, Rp, bobKey.Assert(challenge.OptionsJson));
            result.Succeeded.Should().BeFalse("bob nie może potwierdzić logowania alice własnym passkey");
        }

        [Fact]
        public async Task Login_WithUnknownTicket_IsRejected()
        {
            var result = await Service().CompleteLoginAsync("deadbeef", Rp, "{}");
            result.Succeeded.Should().BeFalse();
        }

        [Fact]
        public async Task BeginLogin_WithoutPasskeys_ReturnsNull()
        {
            var alice = User(required: true);
            (await Service().BeginLoginAsync(alice.Id, Rp)).Should().BeNull();
        }

        [Fact]
        public async Task Remove_LastPasskeyIsBlocked_WhenRequired_ButAllowedOtherwise()
        {
            var alice = User(required: true);
            var first = await RegisterAsync(alice, new SoftwareAuthenticator(), "first");

            (await Service().RemoveAsync(alice.Id, first.Id)).Outcome.Should().Be(PasskeyOutcome.LastPasskeyRequired);

            var second = await RegisterAsync(alice, new SoftwareAuthenticator(), "second");
            (await Service().RemoveAsync(alice.Id, first.Id)).Succeeded.Should().BeTrue();
            (await Service().RemoveAsync(alice.Id, second.Id)).Outcome.Should().Be(PasskeyOutcome.LastPasskeyRequired);

            world.UpdateUser(alice.Id, u => u.PasskeyRequired = false);
            (await Service().RemoveAsync(alice.Id, second.Id)).Succeeded.Should().BeTrue();
            world.AuditEvents().Count(e => e.Action == AuditActions.PasskeyRemoved).Should().Be(2);
        }

        [Fact]
        public async Task Remove_AnotherUsersPasskey_IsNotFound()
        {
            var alice = User();
            var bob = User("bob");
            var key = await RegisterAsync(alice, new SoftwareAuthenticator());
            (await Service().RemoveAsync(bob.Id, key.Id)).Outcome.Should().Be(PasskeyOutcome.NotFound);
        }

        [Fact]
        public async Task AdminReset_RemovesAllPasskeys_RotatesStamp_AndAudits()
        {
            var admin = User("root", Role.AdministratorId);
            var alice = User(required: true);
            await RegisterAsync(alice, new SoftwareAuthenticator(), "a");
            await RegisterAsync(alice, new SoftwareAuthenticator(), "b");
            string stampBefore = world.NewContext().AppUsers.Single(u => u.Id == alice.Id).SecurityStamp;

            (await Service().ResetAsync(admin.Id, alice.Id)).Should().Be(2);

            (await Service().CountAsync(alice.Id)).Should().Be(0);
            world.NewContext().AppUsers.Single(u => u.Id == alice.Id).SecurityStamp.Should().NotBe(stampBefore);
            world.AuditEvents().Should().ContainSingle(e => e.Action == AuditActions.PasskeyReset && e.ActorUserId == admin.Id);
        }

        [Fact]
        public async Task Registration_AllowsASecondDevice_AndExcludesExistingCredentials()
        {
            var alice = User();
            await RegisterAsync(alice, new SoftwareAuthenticator(), "first");
            string options = await Service().BeginRegistrationAsync(alice.Id, Rp);
            using JsonDocument doc = JsonDocument.Parse(options);
            doc.RootElement.GetProperty("excludeCredentials").GetArrayLength().Should().Be(1);
        }

        [Fact]
        public void Enforcement_AppliesOnlyToLocalNonAdministrators()
        {
            new AppUser { PasskeyRequired = true, PasswordHash = "x", RoleId = Role.UserId }.PasskeyEnforced.Should().BeTrue();
            new AppUser { PasskeyRequired = true, PasswordHash = "x", RoleId = Role.AdministratorId }.PasskeyEnforced.Should().BeFalse("administrator nigdy nie jest zmuszany do MFA");
            new AppUser { PasskeyRequired = true, PasswordHash = null, RoleId = Role.UserId }.PasskeyEnforced.Should().BeFalse("konto Entra nie ma hasła");
            new AppUser { PasskeyRequired = false, PasswordHash = "x", RoleId = Role.UserId }.PasskeyEnforced.Should().BeFalse();
        }

        [Fact]
        public async Task Principal_WithoutPasskey_IsLimitedUntilEnrolled_ButApiTokenIsNever()
        {
            var user = new AppUser { UserName = "alice", NormalizedUserName = "ALICE", PasswordHash = "x", RoleId = Role.UserId, PasskeyRequired = true };

            var cookie = AppAuth.CreatePrincipal(user);
            AppAuth.PasskeyEnrollmentPending(cookie).Should().BeTrue();
            (await Allowed(cookie, AppAuth.AuthenticatedUserPolicy)).Should().BeFalse("sesja bez passkey nie ma dostępu do reszty API");
            (await Allowed(cookie, AppAuth.PasswordChangePolicy)).Should().BeTrue("rejestracja passkey musi być możliwa");

            user.PasskeyCount = 1;
            AppAuth.PasskeyEnrollmentPending(AppAuth.CreatePrincipal(user)).Should().BeFalse();
            (await Allowed(AppAuth.CreatePrincipal(user), AppAuth.AuthenticatedUserPolicy)).Should().BeTrue();

            // Token API działa bez MFA, także gdy konto wymaga passkey i nie ma żadnego.
            user.PasskeyCount = 0;
            var token = AppAuth.CreateTokenPrincipal(user, Guid.NewGuid());
            AppAuth.PasskeyEnrollmentPending(token).Should().BeFalse();
            (await Allowed(token, AppAuth.AuthenticatedUserPolicy)).Should().BeTrue();
        }

        [Fact]
        public async Task ApiToken_OfUserRequiringPasskey_StillValidates()
        {
            var alice = User(required: true);
            var tokens = new ApiTokenService(world.NewContext(), world.AuditLogFor(), new AccountServiceTests.ManualTimeProvider(DateTimeOffset.UtcNow));
            var created = await tokens.CreateAsync(alice.Id, "CI", 30);
            created.Succeeded.Should().BeTrue();

            var validation = await tokens.ValidateAsync(created.Secret);
            validation.Succeeded.Should().BeTrue("tokeny API nie podlegają wymaganiu passkey");
            validation.User.Id.Should().Be(alice.Id);
        }

        [Fact]
        public async Task AccountService_LoadsPasskeyCount_OnlyForEnforcedAccounts()
        {
            var alice = User(required: true);
            var accounts = new AccountService(world.NewContext(), new AppPasswordHasher(), new PasswordPolicy());
            (await accounts.FindUserForSessionAsync(alice.Id)).PasskeyCount.Should().Be(0);

            await RegisterAsync(alice, new SoftwareAuthenticator());
            accounts = new AccountService(world.NewContext(), new AppPasswordHasher(), new PasswordPolicy());
            (await accounts.FindUserForSessionAsync(alice.Id)).PasskeyCount.Should().Be(1);
        }

        [Fact]
        public async Task DeviceBoundOnly_RejectsSyncedPasskeyRegistration_ButAcceptsDeviceBound()
        {
            var alice = User();
            string options = await Service().BeginRegistrationAsync(alice.Id, BoundRp);
            var synced = await Service().CompleteRegistrationAsync(alice.Id, BoundRp, "Synced", new SoftwareAuthenticator().Register(options, backupEligible: true));
            synced.Succeeded.Should().BeFalse();
            synced.Error.Should().Contain("device-bound");

            options = await Service().BeginRegistrationAsync(alice.Id, BoundRp);
            (await Service().CompleteRegistrationAsync(alice.Id, BoundRp, "Bound", new SoftwareAuthenticator().Register(options))).Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task DeviceBoundOnly_PreviouslyRegisteredSyncedPasskey_CannotSignInAndDoesNotCount()
        {
            var alice = User(required: true);
            var authenticator = new SoftwareAuthenticator();
            string options = await Service().BeginRegistrationAsync(alice.Id, Rp);
            (await Service().CompleteRegistrationAsync(alice.Id, Rp, "Old synced", authenticator.Register(options, backupEligible: true))).Succeeded.Should().BeTrue();

            (await Service().BeginLoginAsync(alice.Id, BoundRp)).Should().BeNull("jedyny passkey jest synchronizowany");
            (await Service().BeginLoginAsync(alice.Id, Rp)).Should().NotBeNull();

            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>()).Build();
            var accounts = new AccountService(world.NewContext(), new AppPasswordHasher(), new PasswordPolicy(), configuration: config);
            var principal = AppAuth.CreatePrincipal(await accounts.FindUserForSessionAsync(alice.Id));
            AppAuth.PasskeyEnrollmentPending(principal).Should().BeTrue("synchronizowany passkey się nie liczy, trzeba zarejestrować nowy");
        }

        [Fact]
        public void GlobalRequirement_EnforcesLocalUsersOnly_AndCombinesWithPerUserFlag()
        {
            new AppUser { PasswordHash = "x", RoleId = Role.UserId, GlobalPasskeyRequired = true }.PasskeyEnforced.Should().BeTrue();
            new AppUser { PasswordHash = "x", RoleId = Role.AdministratorId, GlobalPasskeyRequired = true }.PasskeyEnforced.Should().BeFalse("administrator jest zawsze wyłączony");
            new AppUser { PasswordHash = null, RoleId = Role.UserId, GlobalPasskeyRequired = true }.PasskeyEnforced.Should().BeFalse("konto Entra");
            new AppUser { PasswordHash = "x", RoleId = Role.UserId, PasskeyRequired = true, GlobalPasskeyRequired = false }.PasskeyEnforced.Should().BeTrue("flaga konta działa bez globalnej");
            new AppUser { PasswordHash = "x", RoleId = Role.UserId }.PasskeyEnforced.Should().BeFalse();
        }

        [Fact]
        public async Task GlobalSetting_EnablingEndsSessionsOfLocalUsersOnly_AuditsAndReportsCounts()
        {
            var admin = User("root", Role.AdministratorId);
            var alice = User();
            var bob = User("bob");
            var sessions = new WebSessionService(world.NewContext());
            Guid aliceSession = await sessions.CreateAsync(alice.Id, "127.0.0.1");
            Guid adminSession = await sessions.CreateAsync(admin.Id, "127.0.0.1");

            var view = await Service().UpdateSettingsAsync(admin.Id, true, true);

            view.RequireForAllLocalUsers.Should().BeTrue();
            view.LocalUsers.Should().Be(2);
            view.UsersWithoutPasskey.Should().Be(2);
            view.SessionsEnded.Should().Be(1);
            (await new WebSessionService(world.NewContext()).ValidateAsync(aliceSession, alice.Id)).Should().BeFalse();
            (await new WebSessionService(world.NewContext()).ValidateAsync(adminSession, admin.Id)).Should().BeTrue();
            world.AuditEvents().Should().ContainSingle(e => e.Action == AuditActions.PasskeySettingsUpdated && e.ActorUserId == admin.Id);

            // Bez zmiany wartości nic się nie dzieje i nie ma nowego wpisu audytu.
            await Service().UpdateSettingsAsync(admin.Id, true, true);
            world.AuditEvents().Count(e => e.Action == AuditActions.PasskeySettingsUpdated).Should().Be(1);

            var off = await Service().UpdateSettingsAsync(admin.Id, false, true);
            off.RequireForAllLocalUsers.Should().BeFalse();
            off.UsersWithoutPasskey.Should().Be(0);
            bob.Should().NotBeNull();
        }

        [Fact]
        public async Task GlobalSetting_LimitsUsersWithoutPasskey_ButNotAdminOrApiToken()
        {
            var admin = User("root", Role.AdministratorId);
            var alice = User();
            await Service().UpdateSettingsAsync(admin.Id, true, true);

            var accounts = new AccountService(world.NewContext(), new AppPasswordHasher(), new PasswordPolicy());
            AppAuth.PasskeyEnrollmentPending(AppAuth.CreatePrincipal(await accounts.FindUserForSessionAsync(alice.Id))).Should().BeTrue();
            AppAuth.PasskeyEnrollmentPending(AppAuth.CreatePrincipal(await accounts.FindUserForSessionAsync(admin.Id))).Should().BeFalse();

            var tokens = new ApiTokenService(world.NewContext(), world.AuditLogFor(), new AccountServiceTests.ManualTimeProvider(DateTimeOffset.UtcNow));
            var created = await tokens.CreateAsync(alice.Id, "CI", 30);
            (await tokens.ValidateAsync(created.Secret)).Succeeded.Should().BeTrue("tokeny API są zwolnione także z wymagania globalnego");

            // Po rejestracji passkey ograniczenie znika; ostatniego passkey nie można już usunąć.
            var key = await RegisterAsync(alice, new SoftwareAuthenticator());
            accounts = new AccountService(world.NewContext(), new AppPasswordHasher(), new PasswordPolicy());
            AppAuth.PasskeyEnrollmentPending(AppAuth.CreatePrincipal(await accounts.FindUserForSessionAsync(alice.Id))).Should().BeFalse();
            (await Service().RemoveAsync(alice.Id, key.Id)).Outcome.Should().Be(PasskeyOutcome.LastPasskeyRequired);

            // Wyłączenie globalnego wymagania zostawia wymagania per użytkownik.
            world.UpdateUser(alice.Id, u => u.PasskeyRequired = true);
            await Service().UpdateSettingsAsync(admin.Id, false, true);
            (await Service().RemoveAsync(alice.Id, key.Id)).Outcome.Should().Be(PasskeyOutcome.LastPasskeyRequired);
        }

        [Fact]
        public void CeremonyStore_ExpiresEntries()
        {
            var clock = new AccountServiceTests.ManualTimeProvider(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
            var expiring = new PasskeyCeremonyStore(clock);
            string key = expiring.Put(Guid.NewGuid(), "{}");
            clock.Advance(PasskeyCeremonyStore.Lifetime + TimeSpan.FromSeconds(1));
            expiring.Take(key).Should().BeNull();
        }

        [Fact]
        public void RelyingParty_DefaultsToRequestHost_AndConfigurationOverrides()
        {
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            http.Request.Scheme = "https";
            http.Request.Host = new Microsoft.AspNetCore.Http.HostString("mail.example.test", 5443);

            var rp = PasskeyRelyingPartyResolver.Resolve(null, http.Request);
            rp.RpId.Should().Be("mail.example.test");
            rp.Origins.Should().Equal("https://mail.example.test:5443");
            rp.RequireDeviceBound.Should().BeTrue("domyślnie tylko passkeys związane z urządzeniem");

            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
            {
                ["Passkeys:RpId"] = "example.test",
                ["Passkeys:Origins:0"] = "https://a.example.test",
                ["Passkeys:Origins:1"] = "https://b.example.test:5443",
                ["Passkeys:RequireDeviceBound"] = "false",
            }).Build();
            var pinned = PasskeyRelyingPartyResolver.Resolve(config, http.Request);
            pinned.RpId.Should().Be("example.test");
            pinned.Origins.Should().Equal("https://a.example.test", "https://b.example.test:5443");
            pinned.RequireDeviceBound.Should().BeFalse("jawne false dopuszcza passkeys synchronizowane");
        }

        private static async Task<bool> Allowed(ClaimsPrincipal principal, string policy)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddAuthorization(AppAuth.AddPolicies);
            return (await services.BuildServiceProvider().GetRequiredService<IAuthorizationService>()
                .AuthorizeAsync(principal, null, policy)).Succeeded;
        }
    }
}
