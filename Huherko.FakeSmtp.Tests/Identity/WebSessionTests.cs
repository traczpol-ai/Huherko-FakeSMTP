using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>
    /// O8 (ADR-038): sesje Web po stronie serwera. Wylogowanie unieważnia sesję, więc skopiowane cookie przestaje
    /// działać; inne sesje tego samego użytkownika zostają; bezczynność ponad ważność cookie kończy sesję.
    /// </summary>
    public class WebSessionTests : IDisposable
    {
        private readonly SqliteInMemory db = new SqliteInMemory();
        private readonly AccountServiceTests.ManualTimeProvider clock =
            new AccountServiceTests.ManualTimeProvider(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
        private readonly AppPasswordHasher hasher = new AppPasswordHasher();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private async Task<AppUser> AddUser(string userName)
        {
            await using var context = NewContext();
            var user = new AppUser { UserName = userName, NormalizedUserName = AppUser.NormalizeUserName(userName), RoleId = Role.UserId };
            hasher.SetPassword(user, AccountServiceTests.Password);
            context.AppUsers.Add(user);
            await context.SaveChangesAsync();
            return user;
        }

        private async Task<T> With<T>(Func<WebSessionService, Task<T>> action)
        {
            await using var context = NewContext();
            return await action(new WebSessionService(context, clock));
        }

        [Fact]
        public async Task Create_PrunesRevokedAndIdleSessions_SetBased_KeepsLiveOnes()
        {
            // S8-001: pruning is one set-based DELETE, so two logins running at the same moment cannot fail with DbUpdateConcurrencyException.
            var alice = await AddUser("alice");
            Guid revoked = await With(s => s.CreateAsync(alice.Id, "127.0.0.1"));
            Guid idle = await With(s => s.CreateAsync(alice.Id, "127.0.0.1"));
            await With(s => s.RevokeAsync(revoked));
            clock.Advance(WebSessionService.IdleTimeout + TimeSpan.FromMinutes(1));
            Guid live = await With(s => s.CreateAsync(alice.Id, "127.0.0.1"));
            Guid next = await With(s => s.CreateAsync(alice.Id, "127.0.0.1"));

            await using var context = NewContext();
            var ids = await context.WebSessions.Select(x => x.Id).ToListAsync();
            ids.Should().BeEquivalentTo(new[] { live, next }, "revoked and idle rows are gone, live ones stay");
            (await With(s => s.ValidateAsync(idle, alice.Id))).Should().BeFalse();
            (await With(s => s.RevokeAsync(revoked))).Should().BeFalse("revoking an already pruned session is not an error");
        }

        [Fact]
        public async Task Session_IsValidForOwner_UntilRevoked_OtherSessionsSurvive()
        {
            var alice = await AddUser("alice");
            var bob = await AddUser("bob");
            Guid first = await With(s => s.CreateAsync(alice.Id, "127.0.0.1"));
            Guid second = await With(s => s.CreateAsync(alice.Id, "127.0.0.1"));

            (await With(s => s.ValidateAsync(first, alice.Id))).Should().BeTrue();
            (await With(s => s.ValidateAsync(first, bob.Id))).Should().BeFalse("sid innego użytkownika nie pasuje");
            (await With(s => s.ValidateAsync(Guid.NewGuid(), alice.Id))).Should().BeFalse();

            (await With(s => s.RevokeAsync(first))).Should().BeTrue();
            (await With(s => s.RevokeAsync(first))).Should().BeFalse();
            (await With(s => s.ValidateAsync(first, alice.Id))).Should().BeFalse();
            (await With(s => s.ValidateAsync(second, alice.Id))).Should().BeTrue("wylogowanie kończy tylko bieżącą sesję");

            (await With(s => s.RevokeAllAsync(alice.Id))).Should().Be(1);
            (await With(s => s.ValidateAsync(second, alice.Id))).Should().BeFalse();
        }

        [Fact]
        public async Task Session_ExpiresAfterIdleTimeout_SlidingWhileUsed_AndStaleRowsArePruned()
        {
            var alice = await AddUser("alice");
            Guid session = await With(s => s.CreateAsync(alice.Id, null));

            clock.Advance(TimeSpan.FromHours(7));
            (await With(s => s.ValidateAsync(session, alice.Id))).Should().BeTrue();
            clock.Advance(TimeSpan.FromHours(7));
            (await With(s => s.ValidateAsync(session, alice.Id))).Should().BeTrue("użycie przesuwa ważność jak cookie");

            clock.Advance(WebSessionService.IdleTimeout + TimeSpan.FromMinutes(1));
            (await With(s => s.ValidateAsync(session, alice.Id))).Should().BeFalse();

            Guid revoked = await With(s => s.CreateAsync(alice.Id, null));
            await With(s => s.RevokeAsync(revoked));
            await With(s => s.CreateAsync(alice.Id, null));

            await using var context = NewContext();
            context.WebSessions.Select(s => s.Id).ToList().Should().NotContain(new[] { session, revoked })
                .And.HaveCount(1, "wygasłe i unieważnione sesje są sprzątane przy logowaniu");
        }

        [Fact]
        public async Task DeletingUser_DeletesSessions()
        {
            var alice = await AddUser("alice");
            await With(s => s.CreateAsync(alice.Id, null));
            await using var context = NewContext();
            context.AppUsers.Remove(context.AppUsers.Single(u => u.Id == alice.Id));
            await context.SaveChangesAsync();
            (await context.WebSessions.CountAsync()).Should().Be(0);
        }

        private async Task<CookieValidatePrincipalContext> Validate(ClaimsPrincipal principal)
        {
            var services = new ServiceCollection();
            services.AddSingleton(Substitute.For<IAuthenticationService>());
            var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
            var scheme = new AuthenticationScheme(AppAuth.Scheme, null, typeof(CookieAuthenticationHandler));
            var ticket = new AuthenticationTicket(principal, AppAuth.Scheme);
            var context = new CookieValidatePrincipalContext(http, scheme, new CookieAuthenticationOptions(), ticket);

            await using var db1 = NewContext();
            await using var db2 = NewContext();
            var events = new AppCookieEvents(new AccountService(db1, hasher, new PasswordPolicy(), timeProvider: clock),
                new WebSessionService(db2, clock));
            await events.ValidatePrincipal(context);
            return context;
        }

        [Fact]
        public async Task CookieValidation_RequiresLiveServerSession()
        {
            var alice = await AddUser("alice");
            AppUser stored;
            await using (var context = NewContext())
            {
                stored = context.AppUsers.Include(u => u.Role).Single(u => u.Id == alice.Id);
            }

            Guid session = await With(s => s.CreateAsync(alice.Id, null));

            var ok = await Validate(AppAuth.CreatePrincipal(stored, session));
            ok.Principal.Should().NotBeNull();
            AppAuth.GetSessionId(ok.Principal).Should().Be(session, "odświeżony principal zachowuje sid");

            (await Validate(AppAuth.CreatePrincipal(stored))).Principal.Should().BeNull("cookie bez sid (sprzed O8) jest odrzucane");

            await With(s => s.RevokeAsync(session));
            (await Validate(AppAuth.CreatePrincipal(stored, session))).Principal.Should().BeNull("cookie po wylogowaniu jest martwe");
        }
    }
}
