using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>Polityki ról, claimy sesji, filtr CSRF i lista endpointów anonimowych (etap 3c, ADR-019).</summary>
    public class WebAuthorizationTests
    {
        private static AppUser NewUser(int roleId = Role.UserId, bool mustChange = false, bool canRead = false, bool canDelete = false) =>
            new()
            {
                UserName = "alice",
                NormalizedUserName = "ALICE",
                RoleId = roleId,
                MustChangePassword = mustChange,
                CanMarkMessagesRead = canRead,
                CanDeleteMessages = canDelete,
            };

        private static IAuthorizationService NewAuthorizationService()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddAuthorization(AppAuth.AddPolicies);
            return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
        }

        private static async Task<bool> Allowed(ClaimsPrincipal principal, string policy) =>
            (await NewAuthorizationService().AuthorizeAsync(principal, null, policy)).Succeeded;

        private static async Task<bool> AllowedByFallback(ClaimsPrincipal principal)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddAuthorization(AppAuth.AddPolicies);
            var provider = services.BuildServiceProvider();
            var fallback = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value.FallbackPolicy;
            fallback.Should().NotBeNull("FallbackPolicy jest zawsze aktywna, niezależnie od WebAuthenticationRequired");
            return (await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(principal, null, fallback)).Succeeded;
        }

        private static readonly ClaimsPrincipal Anonymous = new(new ClaimsIdentity());

        [Fact]
        public void CreatePrincipal_ContainsIdentityRoleStampAndPermissions()
        {
            var user = NewUser(canRead: true, mustChange: true);

            var principal = AppAuth.CreatePrincipal(user);

            principal.Identity.IsAuthenticated.Should().BeTrue();
            principal.Identity.AuthenticationType.Should().Be(AppAuth.Scheme);
            principal.Identity.Name.Should().Be("alice");
            AppAuth.GetUserId(principal).Should().Be(user.Id);
            principal.IsInRole(Role.UserName).Should().BeTrue();
            principal.FindFirstValue(AppAuth.SecurityStampClaim).Should().Be(user.SecurityStamp);
            AppAuth.MustChangePassword(principal).Should().BeTrue();
            principal.HasClaim(AppAuth.PermissionClaim, AppAuth.PermissionMarkMessagesRead).Should().BeTrue();
            principal.HasClaim(AppAuth.PermissionClaim, AppAuth.PermissionDeleteMessages).Should().BeFalse();
            principal.Claims.Should().NotContain(c => c.Value == user.PasswordHash && c.Value != null);
        }

        [Fact]
        public async Task Anonymous_IsDenied_ByFallbackDefaultAndAdminPolicies()
        {
            (await AllowedByFallback(Anonymous)).Should().BeFalse();
            (await Allowed(Anonymous, AppAuth.AuthenticatedUserPolicy)).Should().BeFalse();
            (await Allowed(Anonymous, AppAuth.AdminOnlyPolicy)).Should().BeFalse();
            (await Allowed(Anonymous, AppAuth.PasswordChangePolicy)).Should().BeFalse();
        }

        [Fact]
        public async Task User_IsAllowedByFallback_ButNotAdminOnly()
        {
            var user = AppAuth.CreatePrincipal(NewUser());

            (await AllowedByFallback(user)).Should().BeTrue();
            (await Allowed(user, AppAuth.AuthenticatedUserPolicy)).Should().BeTrue();
            (await Allowed(user, AppAuth.AdminOnlyPolicy)).Should().BeFalse();
        }

        [Fact]
        public async Task Administrator_IsAllowedByAdminOnly()
        {
            var admin = AppAuth.CreatePrincipal(NewUser(Role.AdministratorId));

            (await Allowed(admin, AppAuth.AdminOnlyPolicy)).Should().BeTrue();
            (await AllowedByFallback(admin)).Should().BeTrue();
        }

        [Fact]
        public async Task PendingPasswordChange_BlocksEverythingExceptPasswordChangePolicy()
        {
            var admin = AppAuth.CreatePrincipal(NewUser(Role.AdministratorId, mustChange: true));

            (await AllowedByFallback(admin)).Should().BeFalse();
            (await Allowed(admin, AppAuth.AuthenticatedUserPolicy)).Should().BeFalse();
            (await Allowed(admin, AppAuth.AdminOnlyPolicy)).Should().BeFalse();
            (await Allowed(admin, AppAuth.PasswordChangePolicy)).Should().BeTrue();
        }

        [Fact]
        public async Task MessagePermissionPolicies_AllowAdministrator_AndOnlyGrantedUsers()
        {
            var admin = AppAuth.CreatePrincipal(NewUser(Role.AdministratorId));
            var plain = AppAuth.CreatePrincipal(NewUser());
            var reader = AppAuth.CreatePrincipal(NewUser(canRead: true));
            var deleter = AppAuth.CreatePrincipal(NewUser(canDelete: true));
            var pendingChange = AppAuth.CreatePrincipal(NewUser(canRead: true, canDelete: true, mustChange: true));

            (await Allowed(admin, AppAuth.CanMarkMessagesReadPolicy)).Should().BeTrue();
            (await Allowed(admin, AppAuth.CanDeleteMessagesPolicy)).Should().BeTrue();
            (await Allowed(plain, AppAuth.CanMarkMessagesReadPolicy)).Should().BeFalse("domyślnie wyłączone (decyzja właściciela)");
            (await Allowed(plain, AppAuth.CanDeleteMessagesPolicy)).Should().BeFalse();
            (await Allowed(reader, AppAuth.CanMarkMessagesReadPolicy)).Should().BeTrue();
            (await Allowed(reader, AppAuth.CanDeleteMessagesPolicy)).Should().BeFalse();
            (await Allowed(deleter, AppAuth.CanDeleteMessagesPolicy)).Should().BeTrue();
            (await Allowed(deleter, AppAuth.CanMarkMessagesReadPolicy)).Should().BeFalse();
            (await Allowed(pendingChange, AppAuth.CanDeleteMessagesPolicy)).Should().BeFalse();
            (await Allowed(Anonymous, AppAuth.CanDeleteMessagesPolicy)).Should().BeFalse();
        }

        private static string PolicyOf(Type controller, string method = null)
        {
            MemberInfo member = method == null ? controller : controller.GetMethod(method);
            member.Should().NotBeNull(method);
            return member.GetCustomAttributes<AuthorizeAttribute>(true).SingleOrDefault()?.Policy;
        }

        /// <summary>
        /// Etap 4: endpointy administracyjne mają jawną politykę egzekwowaną na serwerze. Zmiana tej mapy
        /// musi być świadoma (ADR-020).
        /// </summary>
        [Fact]
        public void AdministrativeEndpoints_RequireAdminOnly_AndMessageActionsRequirePermissions()
        {
            PolicyOf(typeof(AdminUsersController)).Should().Be(AppAuth.InteractiveAdminPolicy);
            PolicyOf(typeof(AdminAccessRulesController)).Should().Be(AppAuth.InteractiveAdminPolicy);
            PolicyOf(typeof(SessionsController)).Should().Be(AppAuth.AdminOnlyPolicy);
            PolicyOf(typeof(ServerLogController)).Should().Be(AppAuth.AdminOnlyPolicy);
            PolicyOf(typeof(ServerController), nameof(ServerController.UpdateServer)).Should().Be(AppAuth.AdminOnlyPolicy);
            PolicyOf(typeof(ServerController), nameof(ServerController.GetServer)).Should().BeNull("odczyt dla zalogowanych, bez sekretów");

            var messages = typeof(MessagesController);
            foreach (var adminAction in new[] { "Reply", "Send", "SendRaw", "RelayMessage", "BulkRelay", "ImportMessage" })
            {
                PolicyOf(messages, adminAction).Should().Be(AppAuth.AdminOnlyPolicy, adminAction);
            }

            PolicyOf(messages, "MarkMessageRead").Should().Be(AppAuth.CanMarkMessagesReadPolicy);
            PolicyOf(messages, "MarkAllRead").Should().Be(AppAuth.CanMarkMessagesReadPolicy);
            PolicyOf(messages, "Delete").Should().Be(AppAuth.CanDeleteMessagesPolicy);
            PolicyOf(messages, "DeleteAll").Should().Be(AppAuth.CanDeleteMessagesPolicy);
            PolicyOf(messages, "BulkDelete").Should().Be(AppAuth.CanDeleteMessagesPolicy, "ADR-049: to samo uprawnienie co usuwanie jednej wiadomości");
            PolicyOf(messages, "GetMessage").Should().BeNull();
        }

        /// <summary>
        /// Strażnik na przyszłość: anonimowo dostępne są wyłącznie /setup i logowanie (me/login/logout).
        /// Nowy kontroler lub akcja z [AllowAnonymous] musi zostać świadomie dopisany tutaj.
        /// </summary>
        [Fact]
        public void OnlyWhitelistedEndpoints_AllowAnonymous()
        {
            var allowed = new HashSet<string>
            {
                "SetupController.*",
                "EntraAuthController.*", // ADR-063: logowanie przez Entra ID (status, start, powrót)
                "CspReportController.*", // SA-008: browser CSP reports also come from the login page; stores nothing, body limited
                "BrandingController.*", // ADR-071: nazwa instancji i logo muszą być znane stronie logowania
                "HealthController.*", // stage 10: liveness/readiness probe (Docker HEALTHCHECK, load balancers); answers only ok/degraded/unavailable
                "AccountController.Me",
                "AccountController.Login",
                "AccountController.LoginWithPasskey", // ADR-076: drugi krok logowania (wyzwanie z hasła)
                "AccountController.Logout",
            };

            var controllers = typeof(AccountController).Assembly.GetTypes()
                .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract);

            var anonymous = new List<string>();
            foreach (var controller in controllers)
            {
                bool controllerAnonymous = controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any();
                if (controllerAnonymous)
                {
                    anonymous.Add(controller.Name + ".*");
                    continue;
                }

                anonymous.AddRange(controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                    .Where(m => m.GetCustomAttributes<AllowAnonymousAttribute>(true).Any())
                    .Select(m => controller.Name + "." + m.Name));
            }

            anonymous.Should().BeEquivalentTo(allowed);
        }

        private static AuthorizationFilterContext FilterContext(string method, ClaimsPrincipal user, params IFilterMetadata[] filters)
        {
            var http = new DefaultHttpContext { User = user };
            http.Request.Method = method;
            var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
            return new AuthorizationFilterContext(action, filters.ToList());
        }

        [Theory]
        [InlineData("GET", false)]
        [InlineData("HEAD", false)]
        [InlineData("OPTIONS", false)]
        [InlineData("POST", true)]
        [InlineData("PUT", true)]
        [InlineData("DELETE", true)]
        [InlineData("PATCH", true)]
        public void CsrfFilter_ValidatesUnsafeMethods_ForCookieSessions(string method, bool expected)
        {
            var user = AppAuth.CreatePrincipal(NewUser());

            CookieAntiforgeryFilter.ShouldValidate(FilterContext(method, user)).Should().Be(expected);
        }

        [Fact]
        public void CsrfFilter_RespectsIgnoreAntiforgeryToken_AndSkipsNonCookieIdentities()
        {
            var user = AppAuth.CreatePrincipal(NewUser());
            CookieAntiforgeryFilter.ShouldValidate(FilterContext("POST", user, new IgnoreAntiforgeryTokenAttribute())).Should().BeFalse();

            var bearer = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "bot") }, "Bearer"));
            CookieAntiforgeryFilter.ShouldValidate(FilterContext("POST", bearer)).Should().BeFalse();
            CookieAntiforgeryFilter.ShouldValidate(FilterContext("POST", Anonymous)).Should().BeFalse();
        }

        [Fact]
        public async Task CsrfFilter_RejectsUnsafeCookieRequestWithoutValidToken()
        {
            var antiforgery = Substitute.For<Microsoft.AspNetCore.Antiforgery.IAntiforgery>();
            antiforgery.IsRequestValidAsync(Arg.Any<HttpContext>()).Returns(false);
            var context = FilterContext("DELETE", AppAuth.CreatePrincipal(NewUser()));

            await new CookieAntiforgeryFilter(antiforgery).OnAuthorizationAsync(context);

            context.Result.Should().BeOfType<BadRequestObjectResult>();
        }

        /// <summary>ADR-086 (upstream #2163): no state-changing action may opt out of the global CSRF filter, except the sign-in and setup forms.</summary>
        [Fact]
        public void OnlySetupAndAccountControllers_OptOutOfGlobalCsrfFilter()
        {
            var unsafeVerbs = new[] { typeof(HttpPostAttribute), typeof(HttpPutAttribute), typeof(HttpDeleteAttribute), typeof(HttpPatchAttribute) };
            var allowed = new[] { typeof(SetupController), typeof(AccountController), typeof(CspReportController) }; // SA-008: browsers send CSP reports without the XSRF header; the endpoint stores nothing

            var offenders = typeof(AccountController).Assembly.GetTypes()
                .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && !allowed.Contains(t))
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(m => unsafeVerbs.Any(v => m.GetCustomAttributes(v, true).Length > 0))
                    .Where(m => m.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>(true) != null
                                || t.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>(true) != null)
                    .Select(m => t.Name + "." + m.Name))
                .ToList();

            offenders.Should().BeEmpty("every cookie-authenticated state-changing action must be covered by CookieAntiforgeryFilter");
        }

        [Fact]
        public void SendReplyRelayAndImportActions_AreUnsafeMethodsCoveredByCsrfFilter()
        {
            var messages = typeof(MessagesController);
            foreach (string name in new[] { nameof(MessagesController.Send), nameof(MessagesController.SendRaw), nameof(MessagesController.ImportMessage), nameof(MessagesController.Reply), nameof(MessagesController.RelayMessage), nameof(MessagesController.BulkRelay) })
            {
                var method = messages.GetMethod(name);
                method.Should().NotBeNull(name);
                method.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>(true).Should().BeNull(name);
                (method.GetCustomAttributes(typeof(HttpPostAttribute), true).Length + method.GetCustomAttributes(typeof(HttpPutAttribute), true).Length)
                    .Should().Be(1, name + " must be POST or PUT, so the filter validates it");
            }

            var context = FilterContext("POST", AppAuth.CreatePrincipal(NewUser(Role.AdministratorId)));
            CookieAntiforgeryFilter.ShouldValidate(context).Should().BeTrue("text/html and message/rfc822 bodies are CORS-simple or cross-site form targets");
        }
    }
}
