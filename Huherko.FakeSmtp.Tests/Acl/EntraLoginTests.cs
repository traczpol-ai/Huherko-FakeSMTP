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
using Microsoft.Extensions.Configuration;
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
        private const string Tenant2 = "33333333-3333-3333-3333-333333333333";
        private const string Client2 = "44444444-4444-4444-4444-444444444444";
        private const string OidA = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
        private const string OidB = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb";

        private readonly AclWorld world = new();
        private readonly IEntraOidcClient oidc = Substitute.For<IEntraOidcClient>();
        private readonly IDataProtectionProvider dataProtection = new EphemeralDataProtectionProvider();

        public void Dispose() => world.Dispose();

        private EntraSignInService Service() => new(world.NewContext(), oidc, world.AuditLogFor());

        private async Task<EntraTenantView> AddTenant(string name, string tenant, string client, bool enabled = true)
        {
            var result = await Service().CreateTenantAsync(new EntraTenantInput { Name = name, TenantId = tenant, ClientId = client, IsEnabled = enabled });
            result.Succeeded.Should().BeTrue(string.Join(";", result.Errors));
            return result.Value;
        }

        private async Task Enable(bool local = true)
        {
            await AddTenant("Contoso", Tenant, Client);
            if (!local)
            {
                var result = await Service().UpdateSettingsAsync(new EntraSettingsInput { LocalLoginEnabled = false });
                result.Succeeded.Should().BeTrue(string.Join(";", result.Errors));
            }
        }

        private static EntraIdentityClaims Claims(string oid, string upn = "alice@contoso.example", string tenant = Tenant) =>
            new() { TenantId = tenant, ObjectId = oid, Upn = upn };

        [Fact]
        public async Task TenantSettings_AreValidated()
        {
            var service = Service();
            EntraTenantInput Valid() => new() { Name = "Contoso", TenantId = Tenant, ClientId = Client, IsEnabled = true };
            (await service.CreateTenantAsync(new EntraTenantInput { Name = "x", IsEnabled = true })).Succeeded.Should().BeFalse("brak Tenant ID i Client ID");
            (await service.CreateTenantAsync(new EntraTenantInput { Name = "x", TenantId = "common", ClientId = Client })).Succeeded.Should().BeFalse();
            (await service.CreateTenantAsync(new EntraTenantInput { TenantId = Tenant, ClientId = Client })).Succeeded.Should().BeFalse("brak nazwy");
            var scopes = Valid(); scopes.Scopes = "openid User.Read";
            (await service.CreateTenantAsync(scopes)).Succeeded.Should().BeFalse();
            var redirect = Valid(); redirect.RedirectUri = "http://evil.example/cb";
            (await service.CreateTenantAsync(redirect)).Succeeded.Should().BeFalse();
            (await service.UpdateSettingsAsync(new EntraSettingsInput { LocalLoginEnabled = false })).Succeeded.Should().BeFalse("nie wolno wyłączyć haseł bez włączonego dzierżawcy");
            var ok = Valid(); ok.RedirectUri = "https://mail.example/api/account/entra/callback";
            (await service.CreateTenantAsync(ok)).Succeeded.Should().BeTrue();
            (await service.CreateTenantAsync(Valid())).Succeeded.Should().BeFalse("ten sam Tenant ID i ta sama nazwa");
            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.EntraTenantCreated);
        }

        [Fact]
        public async Task TenantList_SupportsAddEditDeleteAndDisable()
        {
            var a = await AddTenant("Contoso", Tenant, Client);
            var b = await AddTenant("Fabrikam", Tenant2, Client2, enabled: false);
            (await Service().ListTenantViewsAsync()).Select(t => t.Name).Should().Equal("Contoso", "Fabrikam");

            var edit = await Service().UpdateTenantAsync(b.Id, new EntraTenantInput { Name = "Fabrikam Ltd", TenantId = Tenant2, ClientId = Client2, Scopes = "openid email", IsEnabled = true });
            edit.Succeeded.Should().BeTrue(string.Join(";", edit.Errors));
            (await Service().GetTenantAsync(b.Id)).Scopes.Should().Be("openid email");
            (await Service().UpdateTenantAsync(Guid.NewGuid(), new EntraTenantInput { Name = "x", TenantId = Tenant, ClientId = Client })).NotFound.Should().BeTrue();

            (await Service().DeleteTenantAsync(b.Id)).Succeeded.Should().BeTrue();
            (await Service().DeleteTenantAsync(b.Id)).NotFound.Should().BeTrue();
            (await Service().ListTenantViewsAsync()).Should().ContainSingle().Which.Id.Should().Be(a.Id);
            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.EntraTenantUpdated);
            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.EntraTenantDeleted);
        }

        [Fact]
        public async Task LastEnabledTenant_CannotBeDisabledOrDeleted_WhilePasswordLoginIsOff()
        {
            await Enable(local: false);
            var tenant = (await Service().ListTenantViewsAsync()).Single();
            (await Service().UpdateTenantAsync(tenant.Id, new EntraTenantInput { Name = "Contoso", TenantId = Tenant, ClientId = Client, IsEnabled = false })).Succeeded.Should().BeFalse();
            (await Service().DeleteTenantAsync(tenant.Id)).Succeeded.Should().BeFalse();
            await AddTenant("Fabrikam", Tenant2, Client2);
            (await Service().DeleteTenantAsync(tenant.Id)).Succeeded.Should().BeTrue("drugi włączony dzierżawca zostaje");
        }

        [Fact]
        public async Task Tenant_WithLinkedAccounts_CannotBeDeleted_OrRetargeted()
        {
            var a = await AddTenant("Contoso", Tenant, Client);
            var alice = world.CreateUser("alice");
            (await Service().SetLinkAsync(alice.Id, new EntraLinkInput { ObjectId = OidA })).Succeeded.Should().BeTrue();
            (await Service().ListTenantViewsAsync()).Single().LinkedAccounts.Should().Be(1);
            (await Service().DeleteTenantAsync(a.Id)).Succeeded.Should().BeFalse();
            (await Service().UpdateTenantAsync(a.Id, new EntraTenantInput { Name = "Contoso", TenantId = Tenant2, ClientId = Client, IsEnabled = true })).Succeeded.Should().BeFalse();
            await Service().RemoveLinkAsync(alice.Id);
            (await Service().DeleteTenantAsync(a.Id)).Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task TwoTenants_KeepIdentitiesApart_EvenForTheSameObjectIdAndUpn()
        {
            await AddTenant("Contoso", Tenant, Client);
            await AddTenant("Fabrikam", Tenant2, Client2);
            var alice = world.CreateUser("alice");
            var bob = world.CreateUser("bob");

            (await Service().SetLinkAsync(alice.Id, new EntraLinkInput { ObjectId = OidA })).Succeeded.Should().BeFalse("przy dwóch dzierżawcach trzeba wskazać tenant");
            (await Service().SetLinkAsync(alice.Id, new EntraLinkInput { TenantId = "55555555-5555-5555-5555-555555555555", ObjectId = OidA })).Succeeded.Should().BeFalse("nieskonfigurowany tenant");
            (await Service().SetLinkAsync(alice.Id, new EntraLinkInput { TenantId = Tenant, ObjectId = OidA })).Succeeded.Should().BeTrue();
            (await Service().SetLinkAsync(bob.Id, new EntraLinkInput { TenantId = Tenant2, ObjectId = OidA })).Succeeded.Should().BeTrue("ten sam oid w innym dzierżawcy to inna tożsamość");

            (await Service().ResolveUserAsync(Claims(OidA, tenant: Tenant))).User.Id.Should().Be(alice.Id);
            (await Service().ResolveUserAsync(Claims(OidA, tenant: Tenant2))).User.Id.Should().Be(bob.Id);
            (await Service().ListLinksAsync()).Select(l => l.TenantName).Should().BeEquivalentTo("Contoso", "Fabrikam");
        }

        [Fact]
        public async Task PendingUpn_IsMatchedOnlyInsideItsOwnTenant()
        {
            await AddTenant("Contoso", Tenant, Client);
            await AddTenant("Fabrikam", Tenant2, Client2);
            var alice = world.CreateUser("alice");
            (await Service().SetLinkAsync(alice.Id, new EntraLinkInput { TenantId = Tenant, ExpectedUpn = "alice@contoso.example" })).Succeeded.Should().BeTrue();

            (await Service().ResolveUserAsync(Claims(OidB, "alice@contoso.example", Tenant2))).Outcome.Should().Be(EntraSignInOutcome.NotLinked,
                "taki sam UPN w innym dzierżawcy nie przejmuje konta");
            (await Service().ResolveUserAsync(Claims(OidA, "alice@contoso.example", Tenant))).User.Id.Should().Be(alice.Id);
        }

        [Fact]
        public async Task DisabledTenant_RejectsSignIn_ButKeepsLinks()
        {
            var contoso = await AddTenant("Contoso", Tenant, Client);
            await AddTenant("Fabrikam", Tenant2, Client2);
            var alice = world.CreateUser("alice");
            await Service().SetLinkAsync(alice.Id, new EntraLinkInput { TenantId = Tenant, ObjectId = OidA });

            await Service().UpdateTenantAsync(contoso.Id, new EntraTenantInput { Name = "Contoso", TenantId = Tenant, ClientId = Client, IsEnabled = false });
            (await Service().ResolveUserAsync(Claims(OidA, tenant: Tenant))).Outcome.Should().Be(EntraSignInOutcome.TenantMismatch);
            (await Service().ListLinksAsync()).Should().ContainSingle();

            await Service().UpdateTenantAsync(contoso.Id, new EntraTenantInput { Name = "Contoso", TenantId = Tenant, ClientId = Client, IsEnabled = true });
            (await Service().ResolveUserAsync(Claims(OidA, tenant: Tenant))).Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task EntraAccountCreation_WithTwoTenants_NeedsATenantChoice()
        {
            await AddTenant("Contoso", Tenant, Client);
            await AddTenant("Fabrikam", Tenant2, Client2);
            var noChoice = await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "gina@fabrikam.example", Role = Role.UserName, AuthMethod = "Entra" });
            noChoice.Succeeded.Should().BeFalse("trzeba wybrać dzierżawcę");
            (await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "gina@fabrikam.example", Role = Role.UserName, AuthMethod = "Entra", EntraTenantId = "55555555-5555-5555-5555-555555555555" }))
                .Succeeded.Should().BeFalse("nieskonfigurowany tenant");
            var ok = await Admin().CreateAsync(Guid.Empty, new CreateUserCommand { UserName = "gina@fabrikam.example", Role = Role.UserName, AuthMethod = "Entra", EntraTenantId = Tenant2 });
            ok.Succeeded.Should().BeTrue(string.Join(";", ok.Errors ?? Array.Empty<string>()));
            ok.User.EntraTenantId.Should().Be(Tenant2);

            (await Service().ResolveUserAsync(Claims(OidA, "gina@fabrikam.example", Tenant))).Outcome.Should().Be(EntraSignInOutcome.NotLinked, "adres z innego dzierżawcy");
            (await Service().ResolveUserAsync(Claims(OidA, "gina@fabrikam.example", Tenant2))).User.Id.Should().Be(ok.User.Id);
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

        [Fact]
        public async Task Status_ListsOnlyEnabledTenants_AndLoginTakesTheChosenOne()
        {
            await AddTenant("Contoso", Tenant, Client);
            var fabrikam = await AddTenant("Fabrikam", Tenant2, Client2);
            await AddTenant("Hidden", "66666666-6666-6666-6666-666666666666", Client, enabled: false);

            var (controller, _, http) = ControllerWorld();
            var status = await controller.Status();
            status.Enabled.Should().BeTrue();
            status.Tenants.Select(t => t.Name).Should().BeEquivalentTo("Contoso", "Fabrikam");

            Guid? usedTenantRow = null;
            string usedClient = null;
            oidc.BuildAuthorizationUrlAsync(default, default, default, default, default, default).ReturnsForAnyArgs(ci =>
            {
                usedClient = ci.ArgAt<EntraTenant>(0).ClientId;
                usedTenantRow = ci.ArgAt<EntraTenant>(0).Id;
                return Task.FromResult("https://login.microsoftonline.com/x/authorize");
            });

            ((RedirectResult)await controller.Login(fabrikam.Id)).Url.Should().StartWith("https://login.microsoftonline.com/");
            usedTenantRow.Should().Be(fabrikam.Id);
            usedClient.Should().Be(Client2);
            (await controller.Login(Guid.NewGuid())).Should().BeOfType<NotFoundResult>();
            (await controller.Login()).Should().BeOfType<RedirectResult>().Which.Url.Should().Contain("entra=choose", "przy dwóch dzierżawcach trzeba wybrać");
            http.Response.StatusCode.Should().BeLessThan(500);
        }

        [Fact]
        public async Task FullFlow_ThroughTheSecondTenant_SignsInItsUser()
        {
            await AddTenant("Contoso", Tenant, Client);
            var fabrikam = await AddTenant("Fabrikam", Tenant2, Client2);
            var bob = world.CreateUser("bob");
            await Service().SetLinkAsync(bob.Id, new EntraLinkInput { TenantId = Tenant2, ObjectId = OidB });
            string state = null;
            EntraTenant redeemedFor = null;
            oidc.BuildAuthorizationUrlAsync(default, default, default, default, default, default).ReturnsForAnyArgs(ci =>
            {
                state = ci.ArgAt<string>(2);
                return Task.FromResult("https://login.microsoftonline.com/x/authorize");
            });
            oidc.RedeemCodeAsync(default, default, default, default, default, default).ReturnsForAnyArgs(ci =>
            {
                redeemedFor = ci.ArgAt<EntraTenant>(0);
                return Task.FromResult(Claims(OidB, "bob@fabrikam.example", Tenant2));
            });

            var (start, _, startHttp) = ControllerWorld();
            await start.Login(fabrikam.Id);
            var (callback, auth, callbackHttp) = ControllerWorld();
            callbackHttp.Request.Headers.Cookie = FlowCookie(startHttp);
            var result = await callback.Callback("auth-code", state, null);

            ((RedirectResult)result).Url.Should().Be("/");
            redeemedFor.Id.Should().Be(fabrikam.Id, "kod jest wymieniany w dzierżawcy, z którym rozpoczęto logowanie");
            await auth.Received(1).SignInAsync(Arg.Any<HttpContext>(), AppAuth.Scheme,
                Arg.Is<ClaimsPrincipal>(p => AppAuth.GetUserId(p) == bob.Id), Arg.Any<AuthenticationProperties>());
        }

        [Fact]
        public async Task ReturnFromTheApprovalPage_OpensThePanel_AndSignsNobodyIn()
        {
            await AddTenant("Contoso", Tenant, Client);
            var (callback, auth, _) = ControllerWorld();

            ((RedirectResult)await callback.Callback(null, EntraSetupService.ConsentState, null)).Url.Should().Be("/");
            ((RedirectResult)await callback.Callback("code", EntraSetupService.ConsentState, null)).Url.Should().Contain("entra=denied", "a code always needs the state of a sign-in");

            await auth.DidNotReceiveWithAnyArgs().SignInAsync(default, default, default, default);
        }

        [Theory]
        [InlineData("https", "mail.example", null, "https://mail.example/api/account/entra/callback")]
        [InlineData("http", "localhost:5000", null, "http://localhost:5000/api/account/entra/callback")]
        [InlineData("http", "mail.example", null, null)]
        [InlineData("https", "other.example", "https://mail.example/api/account/entra/callback", "https://mail.example/api/account/entra/callback")]
        public async Task NewTenant_WithoutRedirectUri_GetsTheAddressOfTheAdministrator(string scheme, string host, string given, string expected)
        {
            var controller = new AdminEntraController(Service(), oidc, Substitute.For<IEntraSetupService>()) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            controller.Request.Scheme = scheme;
            controller.Request.Host = new HostString(host);

            var result = await controller.CreateTenant(new EntraTenantInput { Name = "Contoso", TenantId = Tenant, ClientId = Client, RedirectUri = given });

            result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<EntraTenantView>().Which.RedirectUri.Should().Be(expected);
        }

        [Fact]
        public void OidcClient_TakesTheSignInNameFromUsernameOrUpn_NeverFromEmail()
        {
            static Claim C(string type, string value) => new(type, value);

            EntraOidcClient.SignInName([C("email", "mail@x.example"), C("upn", "upn@x.example"), C("preferred_username", "name@x.example")]).Should().Be("name@x.example");
            EntraOidcClient.SignInName([C("email", "mail@x.example"), C("upn", "upn@x.example")]).Should().Be("upn@x.example");
            EntraOidcClient.SignInName([C("email", "alice@contoso.example")]).Should().BeNull("a guest can carry any mail address");
        }

        [Fact]
        public void OidcClient_UsesPerTenantSecrets_AndLegacySecretOnlyForTheOldestTenant()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string>
            {
                ["Entra:ClientSecret"] = "legacy-secret",
                ["Entra:Tenants:0:TenantId"] = Tenant2.ToUpperInvariant(),
                ["Entra:Tenants:0:ClientSecret"] = "fabrikam-secret",
            }).Build();
            var client = new EntraOidcClient(config);
            var old = new EntraTenant { TenantId = Tenant, UsesLegacySecret = true };
            var other = new EntraTenant { TenantId = Tenant2 };
            var third = new EntraTenant { TenantId = "77777777-7777-7777-7777-777777777777" };

            client.IsClientSecretConfigured(old).Should().BeTrue("dawny Entra:ClientSecret dotyczy najstarszego dzierżawcy");
            client.IsClientSecretConfigured(other).Should().BeTrue();
            client.IsClientSecretConfigured(third).Should().BeFalse("sekret innego dzierżawcy nie przecieka");
        }
    }
}
