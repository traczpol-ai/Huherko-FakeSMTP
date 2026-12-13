using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>Nazwy claimów, polityk i schematu uwierzytelniania Web (ADR-003, ADR-019).</summary>
    public static class AppAuth
    {
        public const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;

        public const string CookieName = "fakesmtp.auth";

        /// <summary>O2 (ADR-042): schemat tokenów API (<c>Authorization: Bearer fakesmtp_…</c>).</summary>
        public const string TokenScheme = "ApiToken";

        /// <summary>
        /// Schemat domyślny: żądanie z nagłówkiem <c>Authorization: Bearer</c> idzie wyłącznie do <see cref="TokenScheme"/>,
        /// każde inne do cookie. Nigdy oba naraz, więc token nie dziedziczy sesji przeglądarki i odwrotnie.
        /// </summary>
        public const string AnyScheme = "fakesmtp";

        /// <summary>Identyfikator tokenu API w principalu uwierzytelnionym tokenem.</summary>
        public const string TokenIdClaim = "fakesmtp:token_id";

        /// <summary>Cookie z tokenem antiforgery czytelne dla SPA (axios odsyła je w nagłówku <see cref="AntiforgeryHeaderName"/>).</summary>
        public const string AntiforgeryRequestCookieName = "XSRF-TOKEN";

        public const string AntiforgeryHeaderName = "X-XSRF-TOKEN";

        public const string SecurityStampClaim = "fakesmtp:security_stamp";
        public const string MustChangePasswordClaim = "fakesmtp:must_change_password";
        public const string PermissionClaim = "fakesmtp:permission";

        /// <summary>
        /// ADR-076: konto wymaga passkey, a nie ma jeszcze żadnego. Sesja jest ograniczona (jak przy wymuszonej zmianie hasła):
        /// wolno tylko zarejestrować passkey i się wylogować.
        /// </summary>
        public const string PasskeyEnrollmentClaim = "fakesmtp:passkey_enrollment";

        /// <summary>O8 (ADR-038): identyfikator sesji po stronie serwera (<see cref="DbModel.WebSession"/>).</summary>
        public const string SessionIdClaim = "fakesmtp:sid";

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

        /// <summary>
        /// Jak <see cref="AuthenticatedUserPolicy"/>, ale tylko sesja przeglądarki (cookie), nigdy token API:
        /// zarządzanie tokenami (O2, ADR-042).
        /// </summary>
        public const string InteractiveUserPolicy = "InteractiveUser";

        /// <summary>Jak <see cref="AdminOnlyPolicy"/>, ale tylko sesja przeglądarki (cookie).</summary>
        public const string InteractiveAdminPolicy = "InteractiveAdmin";

        public static ClaimsPrincipal CreatePrincipal(AppUser user) => CreatePrincipal(user, null);

        /// <summary>Principal z identyfikatorem sesji serwera; cookie Web zawsze go ma (O8, ADR-038).</summary>
        public static ClaimsPrincipal CreatePrincipal(AppUser user, Guid? sessionId) => CreatePrincipal(user, sessionId, Scheme);

        /// <summary>Principal uwierzytelniony tokenem API: ta sama rola i uprawnienia co właściciel, bez sesji Web.</summary>
        public static ClaimsPrincipal CreateTokenPrincipal(AppUser user, Guid tokenId)
        {
            ClaimsPrincipal principal = CreatePrincipal(user, null, TokenScheme);
            ((ClaimsIdentity)principal.Identity).AddClaim(new Claim(TokenIdClaim, tokenId.ToString("N")));
            return principal;
        }

        /// <summary>Czy żądanie uwierzytelniono tokenem API (a nie cookie).</summary>
        public static bool IsApiToken(ClaimsPrincipal principal) =>
            principal?.Identity?.IsAuthenticated == true
            && string.Equals(principal.Identity.AuthenticationType, TokenScheme, StringComparison.Ordinal);

        /// <summary>Czy żądanie pochodzi z sesji przeglądarki (cookie).</summary>
        public static bool IsInteractive(ClaimsPrincipal principal) =>
            principal?.Identity?.IsAuthenticated == true
            && string.Equals(principal.Identity.AuthenticationType, Scheme, StringComparison.Ordinal);

        /// <summary>Wybór schematu dla <see cref="AnyScheme"/>: nagłówek Bearer = token, w przeciwnym razie cookie.</summary>
        public static string SelectScheme(HttpContext context)
        {
            string header = context?.Request.Headers.Authorization;
            return header != null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? TokenScheme : Scheme;
        }

        private static ClaimsPrincipal CreatePrincipal(AppUser user, Guid? sessionId, string authenticationType)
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

            if (sessionId.HasValue)
            {
                claims.Add(new Claim(SessionIdClaim, sessionId.Value.ToString("N")));
            }

            if (user.MustChangePassword)
            {
                claims.Add(new Claim(MustChangePasswordClaim, "true"));
            }

            // Tokeny API nigdy nie podlegają wymaganiu passkey (decyzja właściciela): ograniczona sesja dotyczy tylko cookie.
            if (user.PasskeyEnforced && user.PasskeyCount == 0 && authenticationType == Scheme)
            {
                claims.Add(new Claim(PasskeyEnrollmentClaim, "true"));
            }

            if (user.EffectiveCanMarkMessagesRead)
            {
                claims.Add(new Claim(PermissionClaim, PermissionMarkMessagesRead));
            }

            if (user.EffectiveCanDeleteMessages)
            {
                claims.Add(new Claim(PermissionClaim, PermissionDeleteMessages));
            }

            return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType, ClaimTypes.Name, ClaimTypes.Role));
        }

        public static Guid? GetSessionId(ClaimsPrincipal principal)
        {
            string value = principal?.FindFirstValue(SessionIdClaim);
            return Guid.TryParse(value, out Guid id) ? id : null;
        }

        public static Guid? GetUserId(ClaimsPrincipal principal)
        {
            string value = principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(value, out Guid id) ? id : null;
        }

        public static bool MustChangePassword(ClaimsPrincipal principal) =>
            principal?.HasClaim(MustChangePasswordClaim, "true") ?? false;

        public static bool PasskeyEnrollmentPending(ClaimsPrincipal principal) =>
            principal?.HasClaim(PasskeyEnrollmentClaim, "true") ?? false;

        /// <summary>Administrator ma wszystkie uprawnienia; User tylko nadane claimem (decyzja właściciela 2026-12-03).</summary>
        public static bool HasPermission(ClaimsPrincipal principal, string permission) =>
            principal != null && (principal.IsInRole(Role.AdministratorName) || principal.HasClaim(PermissionClaim, permission));

        public static void AddPolicies(AuthorizationOptions options)
        {
            // O2 (ADR-042): zwykłe polityki przyjmują cookie albo token (AnyScheme wybiera jeden po nagłówku).
            AuthorizationPolicy authenticatedUser = new AuthorizationPolicyBuilder(AnyScheme)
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

            // Tylko cookie: token nie może wydawać ani unieważniać tokenów (także cudzych) ani zmieniać hasła.
            AuthorizationPolicy interactiveUser = new AuthorizationPolicyBuilder(Scheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new PasswordChangeNotPendingRequirement())
                .Build();
            options.AddPolicy(InteractiveUserPolicy, interactiveUser);
            options.AddPolicy(InteractiveAdminPolicy, new AuthorizationPolicyBuilder(interactiveUser)
                .RequireRole(Role.AdministratorName)
                .Build());

            // Endpointy bez atrybutu ([Authorize] lub [AllowAnonymous]) i middleware bez endpointu
            // (Swagger) wymagają zalogowania zawsze, niezależnie od WebAuthenticationRequired.
            options.DefaultPolicy = authenticatedUser;
            options.FallbackPolicy = authenticatedUser;
        }
    }

    /// <summary>Wymaganie: użytkownik nie ma zaległej wymuszonej zmiany hasła ani zaległej rejestracji wymaganego passkey.</summary>
    public sealed class PasswordChangeNotPendingRequirement : AuthorizationHandler<PasswordChangeNotPendingRequirement>, IAuthorizationRequirement
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context,
            PasswordChangeNotPendingRequirement requirement)
        {
            if (context.User?.Identity?.IsAuthenticated == true && !AppAuth.MustChangePassword(context.User)
                && !AppAuth.PasskeyEnrollmentPending(context.User))
            {
                context.Succeed(requirement);
            }
            else
            {
                context.Fail(new AuthorizationFailureReason(this, "Password change or passkey enrollment required"));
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
        private readonly IWebSessionService sessions;

        public AppCookieEvents(IAccountService accountService, IWebSessionService sessions)
        {
            this.accountService = accountService;
            this.sessions = sessions;
        }

        public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
        {
            Guid? userId = AppAuth.GetUserId(context.Principal);
            string stamp = context.Principal?.FindFirstValue(AppAuth.SecurityStampClaim);
            Guid? sessionId = AppAuth.GetSessionId(context.Principal);
            AppUser user = userId.HasValue
                ? await accountService.FindActiveUserAsync(userId.Value, stamp, context.HttpContext.RequestAborted)
                : null;

            // O8 (ADR-038): cookie musi wskazywać ważną sesję serwera. Wylogowanie ją unieważnia, więc kopia cookie
            // (np. przechwycona albo z innej karty) przestaje działać. Cookie sprzed O8 (bez sid) = ponowne logowanie.
            if (user != null && (!sessionId.HasValue
                    || !await sessions.ValidateAsync(sessionId.Value, user.Id, context.HttpContext.RequestAborted)))
            {
                user = null;
            }

            if (user == null)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(AppAuth.Scheme);
                return;
            }

            context.ReplacePrincipal(AppAuth.CreatePrincipal(user, sessionId));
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
