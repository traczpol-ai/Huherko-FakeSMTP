using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Rnwood.Smtp4dev.DbModel;

namespace Rnwood.Smtp4dev.Server.Identity
{
    /// <summary>Nazwy claimów, polityk i schematu uwierzytelniania Web (ADR-003, ADR-019).</summary>
    public static class AppAuth
    {
        public const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;

        public const string CookieName = "smtp4dev.auth";

        /// <summary>Cookie z tokenem antiforgery czytelne dla SPA (axios odsyła je w nagłówku <see cref="AntiforgeryHeaderName"/>).</summary>
        public const string AntiforgeryRequestCookieName = "XSRF-TOKEN";

        public const string AntiforgeryHeaderName = "X-XSRF-TOKEN";

        public const string SecurityStampClaim = "smtp4dev:security_stamp";
        public const string MustChangePasswordClaim = "smtp4dev:must_change_password";
        public const string PermissionClaim = "smtp4dev:permission";

        public const string PermissionMarkMessagesRead = "messages:mark_read";
        public const string PermissionDeleteMessages = "messages:delete";

        /// <summary>Zalogowany, aktywny użytkownik bez zaległej wymuszonej zmiany hasła. Domyślna i fallback.</summary>
        public const string AuthenticatedUserPolicy = "AuthenticatedUser";

        /// <summary>Jak <see cref="AuthenticatedUserPolicy"/> plus rola Administrator.</summary>
        public const string AdminOnlyPolicy = "AdminOnly";

        /// <summary>Administrator albo użytkownik z uprawnieniem oznaczania wiadomości jako przeczytane (etap 4).</summary>
        public const string CanMarkMessagesReadPolicy = "CanMarkMessagesRead";

        /// <summary>Administrator albo użytkownik z uprawnieniem usuwania wiadomości (etap 4).</summary>
        public const string CanDeleteMessagesPolicy = "CanDeleteMessages";

        /// <summary>Zalogowany, także z wymuszoną zmianą hasła (tylko endpoint zmiany hasła i wylogowanie).</summary>
        public const string PasswordChangePolicy = "PasswordChange";

        public static ClaimsPrincipal CreatePrincipal(AppUser user)
        {
            ArgumentNullException.ThrowIfNull(user);
            string roleName = user.Role?.Name ?? (user.IsAdministrator ? Role.AdministratorName : Role.UserName);

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new(ClaimTypes.Name, user.UserName),
                new(ClaimTypes.Role, roleName),
                new(SecurityStampClaim, user.SecurityStamp),
            };

            if (user.MustChangePassword)
            {
                claims.Add(new Claim(MustChangePasswordClaim, "true"));
            }

            if (user.CanMarkMessagesRead)
            {
                claims.Add(new Claim(PermissionClaim, PermissionMarkMessagesRead));
            }

            if (user.CanDeleteMessages)
            {
                claims.Add(new Claim(PermissionClaim, PermissionDeleteMessages));
            }

            return new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme, ClaimTypes.Name, ClaimTypes.Role));
        }

        public static Guid? GetUserId(ClaimsPrincipal principal)
        {
            string value = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(value, out Guid id) ? id : null;
        }

        public static bool MustChangePassword(ClaimsPrincipal principal) =>
            principal?.HasClaim(MustChangePasswordClaim, "true") ?? false;

        /// <summary>Administrator ma wszystkie uprawnienia; User tylko nadane claimem (decyzja właściciela 2026-12-03).</summary>
        public static bool HasPermission(ClaimsPrincipal principal, string permission) =>
            principal != null && (principal.IsInRole(Role.AdministratorName) || principal.HasClaim(PermissionClaim, permission));

        public static void AddPolicies(AuthorizationOptions options)
        {
            AuthorizationPolicy authenticatedUser = new AuthorizationPolicyBuilder(Scheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new PasswordChangeNotPendingRequirement())
                .Build();

            options.AddPolicy(AuthenticatedUserPolicy, authenticatedUser);
            options.AddPolicy(AdminOnlyPolicy, new AuthorizationPolicyBuilder(authenticatedUser)
                .RequireRole(Role.AdministratorName)
                .Build());
            options.AddPolicy(CanMarkMessagesReadPolicy, new AuthorizationPolicyBuilder(authenticatedUser)
                .RequireAssertion(c => HasPermission(c.User, PermissionMarkMessagesRead))
                .Build());
            options.AddPolicy(CanDeleteMessagesPolicy, new AuthorizationPolicyBuilder(authenticatedUser)
                .RequireAssertion(c => HasPermission(c.User, PermissionDeleteMessages))
                .Build());
            options.AddPolicy(PasswordChangePolicy, new AuthorizationPolicyBuilder(Scheme)
                .RequireAuthenticatedUser()
                .Build());

            // Endpointy bez atrybutu ([Authorize] lub [AllowAnonymous]) i middleware bez endpointu
            // (Swagger) wymagają zalogowania zawsze, niezależnie od WebAuthenticationRequired.
            options.DefaultPolicy = authenticatedUser;
            options.FallbackPolicy = authenticatedUser;
        }
    }

    /// <summary>Wymaganie: użytkownik nie ma zaległej wymuszonej zmiany hasła.</summary>
    public sealed class PasswordChangeNotPendingRequirement : AuthorizationHandler<PasswordChangeNotPendingRequirement>, IAuthorizationRequirement
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context,
            PasswordChangeNotPendingRequirement requirement)
        {
            if (context.User?.Identity?.IsAuthenticated == true && !AppAuth.MustChangePassword(context.User))
            {
                context.Succeed(requirement);
            }
            else
            {
                context.Fail(new AuthorizationFailureReason(this, "Password change required"));
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Zdarzenia cookie: przy każdym żądaniu ponownie wczytuje użytkownika z bazy, odrzuca sesję
    /// wyłączonego/usuniętego konta lub ze starym SecurityStamp i odświeża rolę i uprawnienia.
    /// API i SignalR dostają 401/403 zamiast przekierowania.
    /// </summary>
    public class AppCookieEvents : CookieAuthenticationEvents
    {
        private readonly IAccountService accountService;

        public AppCookieEvents(IAccountService accountService)
        {
            this.accountService = accountService;
        }

        public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
        {
            Guid? userId = AppAuth.GetUserId(context.Principal);
            string stamp = context.Principal?.FindFirstValue(AppAuth.SecurityStampClaim);
            AppUser user = userId.HasValue
                ? await accountService.FindActiveUserAsync(userId.Value, stamp, context.HttpContext.RequestAborted)
                : null;

            if (user == null)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(AppAuth.Scheme);
                return;
            }

            context.ReplacePrincipal(AppAuth.CreatePrincipal(user));
        }

        public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
    }
}
