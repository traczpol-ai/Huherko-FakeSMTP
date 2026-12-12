using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Entra;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-063: logowanie Microsoft Entra ID: powiązania po oid, brak automatycznego zakładania kont, polityka logowania lokalnego.</summary>
    public class EntraLoginTests : IDisposable
    {
        private const string Tenant = "11111111-1111-1111-1111-111111111111";
        private const string Client = "22222222-2222-2222-2222-222222222222";
        private const string OidA = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
        private const string OidB = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";

        private readonly AclWorld world = new();
        private readonly IEntraOidcClient oidc = Substitute.For<IEntraOidcClient>();
        private readonly IDataProtectionProvider dataProtection = new EphemeralDataProtectionProvider();

        public void Dispose() => world.Dispose();

        private EntraSignInService Service() => new(world.NewContext(), oidc, world.AuditLogFor());

        private async Task Enable(bool local = true)
        {
            var result = await Service().UpdateSettingsAsync(new EntraSettingsInput { IsEnabled = true, TenantId = Tenant, ClientId = Client, LocalLoginEnabled = local });
            result.Succeeded.Should().BeTrue(string.Join(";", result.Errors));
        }

        private static EntraIdentityClaims Claims(string oid, string upn = "alice@contoso.example", string tenant = Tenant) =>
            new() { TenantId = tenant, ObjectId = oid, Upn = upn };

        [Fact]
        public async Task Settings_AreValidated()
        {
            var service = Service();
            (await service.UpdateSettingsAsync(new EntraSettingsInput { IsEnabled = true })).Succeeded.Should().BeFalse("brak Tenant ID i Client ID");
            (await service.UpdateSettingsAsync(new EntraSettingsInput { TenantId = "common", ClientId = Client })).Succeeded.Should().BeFalse();
            (await service.UpdateSettingsAsync(new EntraSettingsInput { IsEnabled = true, TenantId = Tenant, ClientId = Client, Scopes = "openid User.Read" })).Succeeded.Should().BeFalse();
            (await service.UpdateSettingsAsync(new EntraSettingsInput { IsEnabled = true, TenantId = Tenant, ClientId = Client, RedirectUri = "http://evil.example/cb" })).Succeeded.Should().BeFalse();
            (await service.UpdateSettingsAsync(new EntraSettingsInput { IsEnabled = false, LocalLoginEnabled = false })).Succeeded.Should().BeFalse("nie wolno wyłączyć haseł bez włączonego Entra");
            (await service.UpdateSettingsAsync(new EntraSettingsInput { IsEnabled = true, TenantId = Tenant, ClientId = Client, RedirectUri = "https://mail.example/api/account/entra/callback" })).Succeeded.Should().BeTrue();
            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.EntraSettingsUpdated);
        }

        [Fact]
        public async Task PendingLink_IsBoundToObjectIdOnFirstLogin_AndLaterLoginsUseOnlyTheObjectId()
        {
            await Enable();
            var alice = world.CreateUser("alice");
            (await Service().SetLinkAsync(alice.Id, new EntraLinkInput { ExpectedUpn = "Alice@Contoso.example" })).Succeeded.Should().BeTrue();

            var first = await Service().ResolveUserAsync(Claims(OidA));
            first.Succeeded.Should().BeTrue();
            first.User.Id.Should().Be(alice.Id);

            // Zmiana UPN w Entra nie ma znaczenia: liczy się oid.
            (await Service().ResolveUserAsync(Claims(OidA, "renamed@contoso.example"))).User.Id.Should().Be(alice.Id);

            // Inny obiekt z tym samym UPN nie przejmuje konta po powiązaniu.
            (await Service().ResolveUserAsync(Claims(OidB))).Outcome.Should().Be(EntraSignInOutcome.NotLinked);
            (await Service().ListLinksAsync()).Single().ObjectId.Should().Be(OidA);
        }

        private UserAdministrationService Admin() => new(world.NewContext(), new AppPasswordHasher(), new PasswordPolicy());

        [Fact]
        public async Task EntraAccount_CreatedWithoutPassword_IsMappedByEmailOnFirstSignIn()
        {
            await Enable();
            var created = await Admin().CreateAsync(Guid.Empty, new CreateUserCommand
            {
                UserName = "Carol@Contoso.example",
                Role = Role.UserName,
                AuthMethod = "Entra",
            });
            created.Succeeded.Should().BeTrue(string.Join(";", created.Errors ?? Array.Empty<string>()));
            created.User.AuthMethod.Should().Be("Entra");
            created.User.EntraUpn.Should().Be("carol@contoso.example");
            created.User.EntraLinked.Should().BeFalse();
            created.User.MustChangePassword.Should().BeFalse();

            AppUser stored = world.NewContext().AppUsers.Single(u => u.Id == created.User.Id);
            stored.PasswordHash.Should().BeNull("konto Entra nie ma hasła");

            var result = await Service().ResolveUserAsync(Claims(OidA, "CAROL@contoso.example"));
            result.Succeeded.Should().BeTrue();
            result.User.Id.Should().Be(created.User.Id);
            (await Admin().GetAsync(created.User.Id)).EntraLinked.Should().BeTrue();

            // Po powiązaniu liczy się tylko oid.
            (await Service().ResolveUserAsync(Claims(OidB, "carol@contoso.example"))).Outcome.Should().Be(EntraSignInOutcome.NotLinked);
        }

        [Fact]
        public async Task EntraAccount_Creation_RequiresTenant_ValidEmail_AndUniqueUpn()
        {
            var noTenant = await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "dave@contoso.example", Role = Role.UserName, AuthMethod = "Entra" });
            noTenant.Succeeded.Should().BeFalse("najpierw trzeba ustawić Tenant ID");

            await Enable();
            (await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "dave", Role = Role.UserName, AuthMethod = "Entra" }))
                .Succeeded.Should().BeFalse("login nie jest adresem e-mail i nie podano EntraUpn");
            (await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "dave", EntraUpn = "dave@contoso.example", Role = Role.UserName, AuthMethod = "Entra" }))
                .Succeeded.Should().BeTrue();
            (await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "dave2", EntraUpn = "Dave@contoso.example", Role = Role.UserName, AuthMethod = "Entra" }))
                .Succeeded.Should().BeFalse("ten sam UPN nie może czekać na dwóch kontach");
            (await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "erin", Role = Role.UserName, AuthMethod = "Kerberos" }))
                .Succeeded.Should().BeFalse("nieznana metoda uwierzytelniania");
        }

        [Fact]
        public async Task LocalAccount_StillNeedsPassword_AndIsNotMappedByEmail()
        {
            await Enable();
            (await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "frank@contoso.example", Role = Role.UserName }))
                .Succeeded.Should().BeFalse("konto lokalne wymaga hasła");
            var ok = await Admin().CreateAsync(Guid.Empty, new CreateUserCommand
            {
                UserName = "frank@contoso.example", Role = Role.UserName, Password = "Tymczasowe-Haslo-Zielone7", ConfirmPassword = "Tymczasowe-Haslo-Zielone7",
            });
            ok.Succeeded.Should().BeTrue();
            ok.User.AuthMethod.Should().Be("Local");
            (await Service().ResolveUserAsync(Claims(OidA, "frank@contoso.example"))).Outcome.Should().Be(EntraSignInOutcome.NotLinked,
                "konto lokalne bez wpisu Entra nie jest mapowane automatycznie");
        }

        [Fact]
        public async Task UnlinkedIdentity_IsRejected_AndNoAccountIsCreated()
        {
            await Enable();
            world.CreateUser("alice");
            int before = world.NewContext().AppUsers.Count();

            (await Service().ResolveUserAsync(Claims(OidA, "stranger@contoso.example"))).Outcome.Should().Be(EntraSignInOutcome.NotLinked);
            (await Service().ResolveUserAsync(Claims(OidA, "alice@contoso.example"))).Outcome.Should().Be(EntraSignInOutcome.NotLinked, "sam adres e-mail nie wystarcza bez wpisu administratora");

            world.NewContext().AppUsers.Count().Should().Be(before);
        }

        [Fact]
        public async Task WrongTenant_DisabledAccount_AndDisabledFeature_AreRejected()
        {
            var alice = world.CreateUser("alice");
            (await Service().ResolveUserAsync(Claims(OidA))).Outcome.Should().Be(EntraSignInOutcome.Disabled);

            await Enable();
            await Service().SetLinkAsync(alice.Id, new EntraLinkInput { ObjectId = OidA });
            (await Service().ResolveUserAsync(Claims(OidA, tenant: "99999999-9999-9999-9999-999999999999"))).Outcome.Should().Be(EntraSignInOutcome.TenantMismatch);

            world.SetEnabled(alice.Id, false);
            (await Service().ResolveUserAsync(Claims(OidA))).Outcome.Should().Be(EntraSignInOutcome.AccountDisabled);
        }

        [Fact]
        public async Task OneEntraObject_CannotBeLinkedToTwoAccounts()
        {
            await Enable();
            var alice = world.CreateUser("alice");
            var bob = world.CreateUser("bob");
            (await Service().SetLinkAsync(alice.Id, new EntraLinkInput { ObjectId = OidA })).Succeeded.Should().BeTrue();
            (await Service().SetLinkAsync(bob.Id, new EntraLinkInput { ObjectId = OidA })).Succeeded.Should().BeFalse();
            (await Service().SetLinkAsync(bob.Id, new EntraLinkInput { ObjectId = "not-a-guid" })).Succeeded.Should().BeFalse();
            (await Service().SetLinkAsync(Guid.NewGuid(), new EntraLinkInput { ObjectId = OidB })).NotFound.Should().BeTrue();
            (await Service().RemoveLinkAsync(alice.Id)).Should().BeTrue();
            (await Service().ResolveUserAsync(Claims(OidA))).Outcome.Should().Be(EntraSignInOutcome.NotLinked);
        }

        [Fact]
        public async Task LocalLoginPolicy_AlwaysAllowsAdministrators_AndBlocksUsersWhenDisabled()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var alice = world.CreateUser("alice");
            (await Service().IsLocalLoginAllowedAsync(alice)).Should().BeTrue();

            await Enable(local: false);
            (await Service().IsLocalLoginAllowedAsync(alice)).Should().BeFalse();
            (await Service().IsLocalLoginAllowedAsync(admin)).Should().BeTrue("lokalny administrator to awaryjne wejście");
        }

        private (EntraAuthController Controller, IAuthenticationService Auth, DefaultHttpContext Http) ControllerWorld()
        {
            var auth = Substitute.For<IAuthenticationService>();
            var services = new ServiceCollection().AddSingleton(auth).BuildServiceProvider();
            var http = new DefaultHttpContext { RequestServices = services };
            http.Request.Scheme = "https";
            http.Request.Host = new HostString("mail.example");
            var controller = new EntraAuthController(Service(), oidc, Substitute.For<IWebSessionService>(), dataProtection, world.AuditLogFor(http))
            {
                ControllerContext = new ControllerContext { HttpContext = http },
            };
            return (controller, auth, http);
        }

        private static string FlowCookie(HttpContext http)
        {
            string setCookie = http.Response.Headers.SetCookie.ToString();
            return setCookie.Split(';')[0];
        }

        [Fact]
        public async Task Callback_WithoutTheFlowCookieOrWithWrongState_IsDenied()
        {
            await Enable();
            var (controller, auth, _) = ControllerWorld();
            var result = await controller.Callback("code", "state", null);
            ((RedirectResult)result).Url.Should().Contain("entra=denied");
            await auth.DidNotReceiveWithAnyArgs().SignInAsync(default, default, default, default);
            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.EntraLoginDenied);
        }

        [Fact]
        public async Task FullFlow_SignsInTheLinkedUser_ThroughPkceAndState()
        {
            await Enable();
            var alice = world.CreateUser("alice");
            await Service().SetLinkAsync(alice.Id, new EntraLinkInput { ObjectId = OidA });
            string capturedState = null, capturedChallenge = null, capturedVerifier = null;
            oidc.BuildAuthorizationUrlAsync(default, default, default, default, default, default).ReturnsForAnyArgs(ci =>
            {
                capturedState = ci.ArgAt<string>(2);
                capturedChallenge = ci.ArgAt<string>(4);
                return Task.FromResult("https://login.microsoftonline.com/x/authorize");
            });
            oidc.RedeemCodeAsync(default, default, default, default, default, default).ReturnsForAnyArgs(ci =>
            {
                capturedVerifier = ci.ArgAt<string>(3);
                return Task.FromResult(Claims(OidA));
            });

            var (start, _, startHttp) = ControllerWorld();
            ((RedirectResult)await start.Login()).Url.Should().StartWith("https://login.microsoftonline.com/");
            capturedChallenge.Should().NotBeNullOrEmpty();

            var (callback, auth, callbackHttp) = ControllerWorld();
            callbackHttp.Request.Headers.Cookie = FlowCookie(startHttp);
            var result = await callback.Callback("auth-code", capturedState, null);

            ((RedirectResult)result).Url.Should().Be("/");
            string expectedChallenge = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(capturedVerifier)))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            capturedChallenge.Should().Be(expectedChallenge, "PKCE: challenge to SHA-256 weryfikatora z cookie");
            await auth.Received(1).SignInAsync(Arg.Any<HttpContext>(), AppAuth.Scheme,
                Arg.Is<ClaimsPrincipal>(p => AppAuth.GetUserId(p) == alice.Id), Arg.Any<AuthenticationProperties>());
            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.LoginSucceeded);
        }

        [Fact]
        public async Task Callback_ForUnlinkedIdentity_DoesNotSignIn()
        {
            await Enable();
            string state = null;
            oidc.BuildAuthorizationUrlAsync(default, default, default, default, default, default).ReturnsForAnyArgs(ci =>
            {
                state = ci.ArgAt<string>(2);
                return Task.FromResult("https://login.microsoftonline.com/x/authorize");
            });
            oidc.RedeemCodeAsync(default, default, default, default, default, default).ReturnsForAnyArgs(Task.FromResult(Claims(OidB, "nobody@contoso.example")));

            var (start, _, startHttp) = ControllerWorld();
            await start.Login();
            var (callback, auth, callbackHttp) = ControllerWorld();
            callbackHttp.Request.Headers.Cookie = FlowCookie(startHttp);
            var result = await callback.Callback("auth-code", state, null);

            ((RedirectResult)result).Url.Should().Contain("entra=denied");
            await auth.DidNotReceiveWithAnyArgs().SignInAsync(default, default, default, default);
        }
    }
}
