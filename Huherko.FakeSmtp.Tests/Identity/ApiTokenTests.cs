using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>O2 (ADR-042): tokeny API (Bearer) w imieniu właściciela.</summary>
    public class ApiTokenTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();
        private readonly AccountServiceTests.ManualTimeProvider clock =
            new AccountServiceTests.ManualTimeProvider(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));

        public void Dispose() => world.Dispose();

        private ApiTokenService Service() => new ApiTokenService(world.NewContext(), world.AuditLogFor(), clock);

        private AppUser User(string name = "alice", int role = Role.UserId)
        {
            var user = world.CreateUser(name, role);
            world.SetPassword(user.Id, AccountServiceTests.Password);
            return user;
        }

        [Fact]
        public async Task Create_ReturnsSecretOnce_StoresOnlyHash_AndValidates()
        {
            var alice = User();
            var created = await Service().CreateAsync(alice.Id, "CI", 30);

            created.Succeeded.Should().BeTrue();
            created.Secret.Should().MatchRegex("^fakesmtp_[0-9a-f]{8}_[A-Za-z0-9_-]{43}$");
            created.Token.Display.Should().StartWith("fakesmtp_").And.EndWith("_…").And.NotContain(created.Secret.Substring("fakesmtp_".Length + 9), "sekret (43 znaki po prefiksie i identyfikatorze) nie może trafić do nazwy wyświetlanej");
            created.Token.ExpiresAt.Should().Be(clock.GetUtcNow().UtcDateTime.AddDays(30));

            using (var context = world.NewContext())
            {
                var row = context.ApiTokens.Single();
                row.TokenHash.Should().Be(ApiTokenFormat.Hash(created.Secret)).And.NotContain(created.Secret);
            }

            var validation = await Service().ValidateAsync(created.Secret);
            validation.Succeeded.Should().BeTrue();
            validation.User.Id.Should().Be(alice.Id);
            validation.User.Role.Should().NotBeNull();
            (await Service().ListAsync(alice.Id)).Single().LastUsedAt.Should().NotBeNull();

            var events = world.AuditEvents();
            events.Should().ContainSingle(e => e.Action == AuditActions.ApiTokenCreated);
            string.Join("|", events.Select(e => e.DetailsJson + e.TargetName)).Should().NotContain(created.Secret.Substring("fakesmtp_".Length + 9));
        }

        [Theory]
        [InlineData(null, 30, "name")]
        [InlineData("   ", 30, "name")]
        [InlineData("ok", 0, "between")]
        [InlineData("ok", 366, "between")]
        public async Task Create_RejectsInvalidInput(string name, int days, string error)
        {
            var alice = User();
            var result = await Service().CreateAsync(alice.Id, name, days);
            result.Succeeded.Should().BeFalse();
            result.Errors.Should().Contain(e => e.Contains(error));
            result.Secret.Should().BeNull();
        }

        [Fact]
        public async Task Create_LimitsActiveTokensPerUser()
        {
            var alice = User();
            for (int i = 0; i < ApiTokenService.MaxActiveTokensPerUser; i++)
            {
                (await Service().CreateAsync(alice.Id, "t" + i, 30)).Succeeded.Should().BeTrue();
            }

            (await Service().CreateAsync(alice.Id, "one too many", 30)).Succeeded.Should().BeFalse();
            var first = (await Service().ListAsync(alice.Id)).Last();
            (await Service().RevokeAsync(alice.Id, first.Id, false)).Should().BeTrue();
            (await Service().CreateAsync(alice.Id, "after revoke", 30)).Succeeded.Should().BeTrue();
        }

        [Theory]
        [InlineData("")]
        [InlineData("garbage")]
        [InlineData("fakesmtp_0000000_short")]
        [InlineData("fakesmtp_00000000_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        public async Task Validate_RejectsUnknownTokens_WithoutAudit(string token)
        {
            User();
            (await Service().ValidateAsync(token)).Succeeded.Should().BeFalse();
            world.AuditEvents().Should().BeEmpty();
        }

        [Fact]
        public async Task Revoked_Expired_DisabledAndLockedOut_AreDenied_AndAuditedOncePerHour()
        {
            var alice = User();
            var bob = User("bob");
            var revoked = await Service().CreateAsync(alice.Id, "revoked", 30);
            var expiring = await Service().CreateAsync(alice.Id, "expiring", 1);
            var bobs = await Service().CreateAsync(bob.Id, "bob", 30);

            (await Service().RevokeAsync(bob.Id, revoked.Token.Id, false)).Should().BeFalse("someone else's token");
            (await Service().RevokeAsync(alice.Id, revoked.Token.Id, false)).Should().BeTrue();
            (await Service().ValidateAsync(revoked.Secret)).Succeeded.Should().BeFalse();
            (await Service().ValidateAsync(revoked.Secret)).Succeeded.Should().BeFalse();

            clock.Advance(TimeSpan.FromDays(1));
            (await Service().ValidateAsync(expiring.Secret)).Succeeded.Should().BeFalse();
            (await Service().ListAsync(alice.Id)).Single(t => t.Name == "expiring").Status.Should().Be("expired");

            world.UpdateUser(bob.Id, u => u.LockoutEnd = clock.GetUtcNow().UtcDateTime.AddMinutes(5));
            (await Service().ValidateAsync(bobs.Secret)).Succeeded.Should().BeFalse();
            world.UpdateUser(bob.Id, u => u.LockoutEnd = null);
            (await Service().ValidateAsync(bobs.Secret)).Succeeded.Should().BeTrue();
            world.SetEnabled(bob.Id, false);
            (await Service().ValidateAsync(bobs.Secret)).Succeeded.Should().BeFalse();

            var denied = world.AuditEvents().Where(e => e.Action == AuditActions.ApiTokenDenied).ToList();
            denied.Select(e => e.DetailsJson).Should().HaveCount(4)
                .And.ContainSingle(d => d.Contains("\"revoked\""))
                .And.ContainSingle(d => d.Contains("\"expired\""))
                .And.ContainSingle(d => d.Contains("\"user_locked_out\""))
                .And.ContainSingle(d => d.Contains("\"user_disabled\""));
            denied.Should().OnlyContain(e => e.Channel == AuditChannels.Api && e.Outcome == AuditOutcome.Denied.ToString());
            world.AuditEvents().Should().ContainSingle(e => e.Action == AuditActions.ApiTokenRevoked);
        }

        [Fact]
        public async Task TokenPrincipal_HasOwnersRoleAndPermissions_ButIsNotInteractive()
        {
            var admin = User("root", Role.AdministratorId);
            var created = await Service().CreateAsync(admin.Id, "ops", 30);
            var validation = await Service().ValidateAsync(created.Secret);

            ClaimsPrincipal principal = AppAuth.CreateTokenPrincipal(validation.User, validation.TokenId);
            principal.Identity.AuthenticationType.Should().Be(AppAuth.TokenScheme);
            principal.IsInRole(Role.AdministratorName).Should().BeTrue();
            AppAuth.GetUserId(principal).Should().Be(admin.Id);
            AppAuth.IsApiToken(principal).Should().BeTrue();
            AppAuth.IsInteractive(principal).Should().BeFalse();
            AppAuth.GetSessionId(principal).Should().BeNull();
        }

        [Fact]
        public async Task AuthenticationPipeline_BearerUsesOnlyTokenScheme()
        {
            var alice = User();
            var created = await Service().CreateAsync(alice.Id, "ci", 30);

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IApiTokenService>(Service());
            services.AddAuthentication(AppAuth.AnyScheme)
                .AddPolicyScheme(AppAuth.AnyScheme, null, o => o.ForwardDefaultSelector = AppAuth.SelectScheme)
                .AddScheme<AuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(AppAuth.TokenScheme, null)
                .AddCookie(AppAuth.Scheme);
            using var provider = services.BuildServiceProvider();

            async Task<AuthenticateResult> Authenticate(string header)
            {
                using var scope = provider.CreateScope();
                var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
                if (header != null)
                {
                    http.Request.Headers.Authorization = header;
                }

                return await http.AuthenticateAsync(AppAuth.AnyScheme);
            }

            var ok = await Authenticate("Bearer " + created.Secret);
            ok.Succeeded.Should().BeTrue();
            ok.Principal.Identity.AuthenticationType.Should().Be(AppAuth.TokenScheme);
            AppAuth.GetUserId(ok.Principal).Should().Be(alice.Id);

            (await Authenticate("Bearer fakesmtp_00000000_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")).Succeeded.Should().BeFalse();
            (await Authenticate("Basic abc")).Succeeded.Should().BeFalse();
            (await Authenticate(null)).Succeeded.Should().BeFalse();
        }
    }
}
