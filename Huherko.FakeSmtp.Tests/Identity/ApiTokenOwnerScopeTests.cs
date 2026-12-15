using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>
    /// ADR-082: token API nie ma własnego zakresu. Działa wyłącznie z tożsamością, rolą i zakresem (ACL) właściciela,
    /// odczytywanymi z bazy przy każdym żądaniu, więc zmiana roli, reguł albo wyłączenie konta działa natychmiast.
    /// </summary>
    public class ApiTokenOwnerScopeTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();
        private readonly AccountServiceTests.ManualTimeProvider clock =
            new AccountServiceTests.ManualTimeProvider(new DateTimeOffset(2026, 12, 15, 8, 0, 0, TimeSpan.Zero));

        public void Dispose() => world.Dispose();

        private ApiTokenService Service() => new ApiTokenService(world.NewContext(), world.AuditLogFor(), clock);

        private AppUser User(string name, int role = Role.UserId, params (AccessRuleType Type, string Value)[] rules)
        {
            var user = world.CreateUser(name, role, true, rules);
            world.SetPassword(user.Id, AccountServiceTests.Password);
            return user;
        }

        /// <summary>Dokładnie to, co robi middleware tokenu: walidacja, principal tokenu, principal ACL.</summary>
        private async Task<(bool Valid, AccessPrincipal Principal, ClaimsPrincipal Claims)> Authenticate(string secret)
        {
            var validation = await Service().ValidateAsync(secret);
            if (!validation.Succeeded)
            {
                return (false, AccessPrincipal.None, null);
            }

            var claims = AppAuth.CreateTokenPrincipal(validation.User, validation.TokenId);
            using var context = world.NewContext();
            var principal = await new MessageAccessService(context).GetPrincipalAsync(claims);
            return (true, principal, claims);
        }

        private async Task<string[]> VisibleSubjects(AccessPrincipal principal)
        {
            using var context = world.NewContext();
            return await new MessageAccessService(context).ApplyScope(context.Messages.AsNoTracking(), principal)
                .Select(m => m.Subject).OrderBy(s => s).ToArrayAsync();
        }

        [Fact]
        public async Task UserToken_SeesExactlyTheOwnersScope()
        {
            var alice = User("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            var bob = User("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            await world.AddMessage("for-alice", new[] { "alice@example.com" });
            await world.AddMessage("for-bob", new[] { "bob@example.com" });
            var token = await Service().CreateAsync(alice.Id, "ci", 30);

            var (valid, principal, claims) = await Authenticate(token.Secret);

            valid.Should().BeTrue();
            principal.UserId.Should().Be(alice.Id);
            principal.IsAdministrator.Should().BeFalse();
            AppAuth.GetUserId(claims).Should().Be(alice.Id);
            (await VisibleSubjects(principal)).Should().Equal("for-alice");
            bob.Id.Should().NotBe(alice.Id);
        }

        [Fact]
        public async Task AdministratorToken_HasAdministratorScope_OfItsOwnerOnly()
        {
            var admin = User("root", Role.AdministratorId);
            await world.AddMessage("one", new[] { "a@example.com" });
            await world.AddMessage("two", new[] { "b@example.com" });
            var token = await Service().CreateAsync(admin.Id, "ops", 30);

            var (_, principal, _) = await Authenticate(token.Secret);

            principal.IsAdministrator.Should().BeTrue();
            principal.UserId.Should().Be(admin.Id);
            (await VisibleSubjects(principal)).Should().Equal("one", "two");
        }

        [Fact]
        public async Task DemotedOwner_TokenImmediatelyLosesAdministratorScope()
        {
            var owner = User("root", Role.AdministratorId);
            await world.AddMessage("one", new[] { "a@example.com" });
            var token = await Service().CreateAsync(owner.Id, "ops", 30);
            (await VisibleSubjects((await Authenticate(token.Secret)).Principal)).Should().Equal("one");

            world.UpdateUser(owner.Id, u => u.RoleId = Role.UserId);

            var (valid, principal, claims) = await Authenticate(token.Secret);
            valid.Should().BeTrue("the token itself is still valid; it inherits the owner's current role");
            claims.IsInRole(Role.AdministratorName).Should().BeFalse();
            principal.IsAdministrator.Should().BeFalse();
            (await VisibleSubjects(principal)).Should().BeEmpty("a user without rules sees nothing");
        }

        [Fact]
        public async Task ChangedRules_AreSeenByTheNextRequestWithTheSameToken()
        {
            var alice = User("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            await world.AddMessage("for-alice", new[] { "alice@example.com" });
            await world.AddMessage("for-carol", new[] { "carol@example.com" });
            var token = await Service().CreateAsync(alice.Id, "ci", 30);
            (await VisibleSubjects((await Authenticate(token.Secret)).Principal)).Should().Equal("for-alice");

            world.AddRule(alice.Id, AccessRuleType.RECIPIENT_EMAIL, "carol@example.com");

            (await VisibleSubjects((await Authenticate(token.Secret)).Principal)).Should().Equal("for-alice", "for-carol");
        }

        [Fact]
        public async Task DisabledOwner_TokenStopsWorking_AndResumesWhenEnabled()
        {
            var alice = User("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            await world.AddMessage("for-alice", new[] { "alice@example.com" });
            var token = await Service().CreateAsync(alice.Id, "ci", 30);

            world.SetEnabled(alice.Id, false);
            var (valid, principal, _) = await Authenticate(token.Secret);
            valid.Should().BeFalse();
            principal.UserId.Should().BeNull();

            world.SetEnabled(alice.Id, true);
            (await Authenticate(token.Secret)).Valid.Should().BeTrue();
        }

        [Fact]
        public async Task TokenOfAnotherUser_NeverGivesAccessToThisUsersMessages()
        {
            var alice = User("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            var bob = User("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            await world.AddMessage("for-alice", new[] { "alice@example.com" });
            await world.AddMessage("for-bob", new[] { "bob@example.com" });
            var bobsToken = await Service().CreateAsync(bob.Id, "bob", 30);

            var (_, principal, _) = await Authenticate(bobsToken.Secret);

            (await VisibleSubjects(principal)).Should().Equal("for-bob");
            alice.Id.Should().NotBe(principal.UserId.Value);
        }
    }
}
