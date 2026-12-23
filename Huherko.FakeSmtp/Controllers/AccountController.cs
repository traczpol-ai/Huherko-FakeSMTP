using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Logowanie Web UI (cookie), wylogowanie, informacja o bieżącym użytkowniku i zmiana własnego
    /// hasła (ADR-003, ADR-019). Żądania zmieniające stan wymagają tokenu antiforgery w nagłówku
    /// <c>X-XSRF-TOKEN</c>; token przychodzi w cookie <c>XSRF-TOKEN</c> z każdej odpowiedzi tego kontrolera.
    /// </summary>
    [Route("api/account")]
    [ApiController]
    [IgnoreAntiforgeryToken] // token sprawdzany w akcjach, aby zwrócić JSON i od razu wydać nowy
    public class AccountController : ControllerBase
    {
        public const string GenericLoginError =
            "Invalid login or password, or the account is temporarily locked.";

        private readonly IAccountService accountService;
        private readonly IAdminBootstrapService bootstrapService;
        private readonly IAntiforgery antiforgery;
        private readonly Huherko.FakeSmtp.Server.Audit.IAuditLog audit;
        private readonly IWebSessionService sessions;
        private readonly Huherko.FakeSmtp.Server.Entra.IEntraSignInService entra;
        private readonly IPasskeyService passkeys;
        private readonly Microsoft.Extensions.Configuration.IConfiguration configuration;

        public AccountController(IAccountService accountService, IAdminBootstrapService bootstrapService, IAntiforgery antiforgery,
            Huherko.FakeSmtp.Server.Audit.IAuditLog audit = null, IWebSessionService sessions = null,
            Huherko.FakeSmtp.Server.Entra.IEntraSignInService entra = null, IPasskeyService passkeys = null,
            Microsoft.Extensions.Configuration.IConfiguration configuration = null)
        {
            this.passkeys = passkeys;
            this.configuration = configuration;
            this.entra = entra;
            this.sessions = sessions ?? throw new ArgumentNullException(nameof(sessions), "O8: server-side Web sessions are required.");
            this.audit = audit ?? Huherko.FakeSmtp.Server.Audit.NullAuditLog.Instance;
            this.accountService = accountService;
            this.bootstrapService = bootstrapService;
            this.antiforgery = antiforgery;
        }

        public class LoginRequest
        {
            public string UserName { get; set; }

            public string Password { get; set; }
        }

        public class PasskeyLoginRequest
        {
            /// <summary>Challenge received as the answer to the password sign-in.</summary>
            public string Ticket { get; set; }

            /// <summary>Answer of the authenticator (result of navigator.credentials.get) as JSON.</summary>
            public System.Text.Json.JsonElement Credential { get; set; }
        }

        public class ChangePasswordRequest
        {
            public string CurrentPassword { get; set; }

            public string NewPassword { get; set; }

            public string ConfirmPassword { get; set; }
        }

        public class AccountInfo
        {
            public bool IsAuthenticated { get; set; }

            public string UserName { get; set; }

            public string Role { get; set; }

            public bool IsAdministrator { get; set; }

            public bool MustChangePassword { get; set; }

            public bool CanMarkMessagesRead { get; set; }

            public bool CanDeleteMessages { get; set; }

            /// <summary>
            /// the password is right, but the account needs a passkey: there is no session yet; the client calls
            /// navigator.credentials.get with PasskeyOptions and sends the result to /login/passkey with PasskeyTicket.
            /// </summary>
            public bool PasskeyRequired { get; set; }

            public string PasskeyTicket { get; set; }

            public System.Text.Json.JsonElement? PasskeyOptions { get; set; }

            /// <summary>The account needs a passkey and has none: the session can only register one.</summary>
            public bool PasskeyEnrollmentRequired { get; set; }

            /// <summary>There is no administrator yet: the first account is created on the page /setup.</summary>
            public bool SetupRequired { get; set; }
        }

        public class ErrorResponse
        {
            public IReadOnlyList<string> Errors { get; set; }
        }

        /// <summary>
        /// State of the session. Available anonymously; sets the cookie with the antiforgery token for the panel.
        /// </summary>
        [HttpGet("me")]
        [AllowAnonymous]
        public async Task<AccountInfo> Me()
        {
            NoStore();
            IssueAntiforgeryToken(User);
            return await Describe(User);
        }

        [HttpPost("login")]
        [AllowAnonymous]
        public async Task<IActionResult> Login([FromBody] LoginRequest request)
        {
            NoStore();
            if (!await antiforgery.IsRequestValidAsync(HttpContext))
            {
                IssueAntiforgeryToken(User);
                return AntiforgeryFailed();
            }

            LoginResult result = await accountService.CheckPasswordSignInAsync(request?.UserName, request?.Password,
                HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                IssueAntiforgeryToken(User);
                return Unauthorized(new ErrorResponse { Errors = new[] { GenericLoginError } });
            }

            // ADR-063: po wyłączeniu logowania hasłem dla użytkowników odmawiamy (administrator zawsze może wejść lokalnie).
            if (entra != null && !await entra.IsLocalLoginAllowedAsync(result.User, HttpContext.RequestAborted))
            {
                await audit.RecordAsync(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.LoginFailed,
                        Huherko.FakeSmtp.Server.Audit.AuditOutcome.Denied) { ActorUnknown = true }
                    .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.User, result.User.Id, result.User.UserName)
                    .With("reason", "local_login_disabled"));
                IssueAntiforgeryToken(User);
                return Unauthorized(new ErrorResponse { Errors = new[] { "Password sign-in is disabled. Use Microsoft sign-in." } });
            }

            // ADR-076: konto lokalne z wymaganym passkey dostaje sesję dopiero po poprawnej odpowiedzi authenticatora.
            // Bez żadnego passkey sesja jest ograniczona do jego rejestracji (claim passkey_enrollment).
            if (passkeys != null && result.User.PasskeyEnforced && result.User.PasskeyCount > 0)
            {
                PasskeyChallenge challenge = await passkeys.BeginLoginAsync(result.User.Id,
                    PasskeyRelyingPartyResolver.Resolve(configuration, Request), HttpContext.RequestAborted);
                if (challenge != null)
                {
                    IssueAntiforgeryToken(User);
                    return Ok(new AccountInfo
                    {
                        IsAuthenticated = false,
                        PasskeyRequired = true,
                        PasskeyTicket = challenge.Ticket,
                        PasskeyOptions = System.Text.Json.JsonDocument.Parse(challenge.OptionsJson).RootElement.Clone(),
                    });
                }
            }

            return await SignInAsync(result.User);
        }

        /// <summary>second sign-in step of accounts that need a passkey.</summary>
        [HttpPost("login/passkey")]
        [AllowAnonymous]
        public async Task<IActionResult> LoginWithPasskey([FromBody] PasskeyLoginRequest request)
        {
            NoStore();
            if (!await antiforgery.IsRequestValidAsync(HttpContext))
            {
                IssueAntiforgeryToken(User);
                return AntiforgeryFailed();
            }

            if (passkeys == null || request == null || request.Credential.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                IssueAntiforgeryToken(User);
                return BadRequest(new ErrorResponse { Errors = new[] { "Passkey sign-in failed." } });
            }

            PasskeyResult result = await passkeys.CompleteLoginAsync(request.Ticket,
                PasskeyRelyingPartyResolver.Resolve(configuration, Request), request.Credential.GetRawText(), HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                IssueAntiforgeryToken(User);
                return Unauthorized(new ErrorResponse { Errors = new[] { result.Error ?? "Passkey sign-in failed." } });
            }

            AppUser user = await accountService.FindUserForSessionAsync(result.User.Id, HttpContext.RequestAborted);
            if (user == null)
            {
                IssueAntiforgeryToken(User);
                return Unauthorized(new ErrorResponse { Errors = new[] { "Passkey sign-in failed." } });
            }

            return await SignInAsync(user);
        }

        private async Task<IActionResult> SignInAsync(AppUser user)
        {
            // O8 (ADR-038): każde logowanie = nowa sesja serwera; cookie niesie tylko jej identyfikator.
            Guid sessionId = await sessions.CreateAsync(user.Id, HttpContext.Connection.RemoteIpAddress?.ToString(),
                HttpContext.RequestAborted);
            ClaimsPrincipal principal = AppAuth.CreatePrincipal(user, sessionId);
            await HttpContext.SignInAsync(AppAuth.Scheme, principal, new AuthenticationProperties { IsPersistent = false });

            // Token antiforgery jest związany z tożsamością, więc po zalogowaniu wydajemy nowy.
            HttpContext.User = principal;
            IssueAntiforgeryToken(principal);
            return Ok(await Describe(principal));
        }

        [HttpPost("logout")]
        [AllowAnonymous]
        public async Task<IActionResult> Logout()
        {
            NoStore();
            if (!await antiforgery.IsRequestValidAsync(HttpContext))
            {
                IssueAntiforgeryToken(User);
                return AntiforgeryFailed();
            }

            if (User?.Identity?.IsAuthenticated == true)
            {
                Guid? userId = AppAuth.GetUserId(User);
                await audit.RecordAsync(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.Logout)
                    .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.User, userId, User.Identity.Name));
            }

            // O8 (ADR-038): unieważnienie po stronie serwera, nie tylko usunięcie cookie z przeglądarki.
            Guid? currentSession = AppAuth.GetSessionId(User);
            if (currentSession.HasValue)
            {
                await sessions.RevokeAsync(currentSession.Value, HttpContext.RequestAborted);
            }

            await HttpContext.SignOutAsync(AppAuth.Scheme);
            var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
            HttpContext.User = anonymous;
            IssueAntiforgeryToken(anonymous);
            return Ok(await Describe(anonymous));
        }

        [HttpPost("change-password")]
        [Authorize(Policy = AppAuth.PasswordChangePolicy)]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
        {
            NoStore();
            if (!await antiforgery.IsRequestValidAsync(HttpContext))
            {
                IssueAntiforgeryToken(User);
                return AntiforgeryFailed();
            }

            Guid? userId = AppAuth.GetUserId(User);
            if (!userId.HasValue)
            {
                return Unauthorized();
            }

            ChangePasswordResult result = await accountService.ChangePasswordAsync(userId.Value, request?.CurrentPassword,
                request?.NewPassword, request?.ConfirmPassword, HttpContext.RequestAborted);

            switch (result.Outcome)
            {
                case ChangePasswordOutcome.Changed:
                    // Nowy SecurityStamp unieważnia stare cookie, także to, więc logujemy ponownie.
                    // Ta sama sesja serwera (sid), nowe claimy; inne sesje użytkownika padają na SecurityStamp.
                    ClaimsPrincipal principal = AppAuth.CreatePrincipal(result.User, AppAuth.GetSessionId(User));
                    await HttpContext.SignInAsync(AppAuth.Scheme, principal, new AuthenticationProperties { IsPersistent = false });
                    HttpContext.User = principal;
                    IssueAntiforgeryToken(principal);
                    return Ok(await Describe(principal));
                case ChangePasswordOutcome.UserNotFound:
                    await HttpContext.SignOutAsync(AppAuth.Scheme);
                    return Unauthorized();
                default:
                    return BadRequest(new ErrorResponse { Errors = result.Errors });
            }
        }

        private async Task<AccountInfo> Describe(ClaimsPrincipal principal)
        {
            if (principal?.Identity?.IsAuthenticated != true)
            {
                return new AccountInfo
                {
                    IsAuthenticated = false,
                    SetupRequired = await bootstrapService.IsBootstrapOpenAsync(HttpContext.RequestAborted),
                };
            }

            return new AccountInfo
            {
                IsAuthenticated = true,
                UserName = principal.Identity.Name,
                Role = principal.FindFirstValue(ClaimTypes.Role),
                IsAdministrator = principal.IsInRole(Role.AdministratorName),
                MustChangePassword = AppAuth.MustChangePassword(principal),
                CanMarkMessagesRead = AppAuth.HasPermission(principal, AppAuth.PermissionMarkMessagesRead),
                CanDeleteMessages = AppAuth.HasPermission(principal, AppAuth.PermissionDeleteMessages),
                PasskeyEnrollmentRequired = AppAuth.PasskeyEnrollmentPending(principal),
            };
        }

        private void IssueAntiforgeryToken(ClaimsPrincipal principal)
        {
            ClaimsPrincipal original = HttpContext.User;
            HttpContext.User = principal ?? original;
            try
            {
                AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(HttpContext);
                if (tokens?.RequestToken == null)
                {
                    return;
                }

                Response.Cookies.Append(AppAuth.AntiforgeryRequestCookieName, tokens.RequestToken, new CookieOptions
                {
                    HttpOnly = false, // SPA musi je przeczytać i odesłać w nagłówku.
                    SameSite = SameSiteMode.Strict,
                    Secure = Request.IsHttps,
                    Path = string.IsNullOrEmpty(Request.PathBase) ? "/" : Request.PathBase.Value,
                    IsEssential = true,
                });
            }
            finally
            {
                HttpContext.User = original;
            }
        }

        private IActionResult AntiforgeryFailed() =>
            BadRequest(new ErrorResponse
            {
                Errors = new[] { "Missing or invalid antiforgery token. Refresh the page and try again." },
            });

        private void NoStore()
        {
            // Both directives: the antiforgery service sets the same two and logs a warning when it has to replace a different value.
            Response.Headers.CacheControl = "no-cache, no-store";
        }
    }
}
