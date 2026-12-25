using System;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using NSwag.Annotations;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Entra;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Logowanie przez Microsoft Entra ID (ADR-063, ADR-072: wielu dzierżawców): przepływ OIDC „authorization code” z PKCE. Entra ID tylko uwierzytelnia;
    /// konto musi być wcześniej powiązane przez administratora, uprawnienia pochodzą z lokalnego konta.
    /// Stan przepływu (state, nonce, weryfikator PKCE) jest w krótko żyjącym, podpisanym cookie HttpOnly.
    /// </summary>
    [Route("api/account/entra")]
    [ApiController]
    [AllowAnonymous]
    public class EntraAuthController : ControllerBase
    {
        public const string StateCookie = "FakeSmtp.EntraFlow";
        private static readonly TimeSpan FlowLifetime = TimeSpan.FromMinutes(10);

        private readonly IEntraSignInService entra;
        private readonly IEntraOidcClient oidc;
        private readonly IWebSessionService sessions;
        private readonly IAuditLog audit;
        private readonly IDataProtector protector;
        private readonly ILogger<EntraAuthController> logger;

        public EntraAuthController(IEntraSignInService entra, IEntraOidcClient oidc, IWebSessionService sessions,
            IDataProtectionProvider dataProtection, IAuditLog audit = null, ILogger<EntraAuthController> logger = null)
        {
            this.entra = entra;
            this.oidc = oidc;
            this.sessions = sessions;
            this.audit = audit ?? NullAuditLog.Instance;
            this.protector = dataProtection.CreateProtector("Huherko.FakeSmtp.EntraFlow.v1");
            this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<EntraAuthController>.Instance;
        }

        public sealed class EntraStatus
        {
            public bool Enabled { get; set; }

            public bool LocalLoginEnabled { get; set; }

            /// <summary>Enabled tenants: one button each on the sign-in page.</summary>
            public System.Collections.Generic.List<EntraTenantChoice> Tenants { get; set; } = new();
        }

        private sealed class FlowState
        {
            public string State { get; set; }

            public string Nonce { get; set; }

            public string Verifier { get; set; }

            public string RedirectUri { get; set; }

            /// <summary>Id konfiguracji dzierżawcy, z którym rozpoczęto logowanie.</summary>
            public Guid TenantRowId { get; set; }

            public long ExpiresAt { get; set; }
        }

        /// <summary>
        /// Whether the sign-in page shows the Entra ID button and the password form. Contains no configuration data.
        /// </summary>
        [HttpGet("status")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraStatus), Description = "")]
        public async Task<EntraStatus> Status()
        {
            Response.Headers.CacheControl = "no-store";
            DbModel.EntraSettings s = await entra.GetSettingsAsync(HttpContext.RequestAborted);
            var tenants = (await entra.ListTenantsAsync(HttpContext.RequestAborted)).Where(t => t.IsEnabled)
                .Select(t => new EntraTenantChoice { Id = t.Id, Name = t.Name }).ToList();
            return new EntraStatus { Enabled = tenants.Count > 0, LocalLoginEnabled = s.LocalLoginEnabled || tenants.Count == 0, Tenants = tenants };
        }

        /// <summary>
        /// Starts the sign-in: redirect to Microsoft. tenant is the Id of the tenant from status; without it, it works
        /// only with exactly one enabled tenant.
        /// </summary>
        [HttpGet("login")]
        public async Task<IActionResult> Login([FromQuery] Guid? tenant = null)
        {
            Response.Headers.CacheControl = "no-store";
            var enabled = (await entra.ListTenantsAsync(HttpContext.RequestAborted)).Where(t => t.IsEnabled).ToList();
            DbModel.EntraTenant settings = tenant.HasValue ? enabled.FirstOrDefault(t => t.Id == tenant.Value) : (enabled.Count == 1 ? enabled[0] : null);
            if (settings == null)
            {
                if (tenant.HasValue || enabled.Count == 0)
                {
                    return NotFound();
                }

                return Redirect(LoginPage("choose"));
            }

            string verifier = RandomToken(48);
            var flow = new FlowState
            {
                State = RandomToken(24),
                Nonce = RandomToken(24),
                Verifier = verifier,
                RedirectUri = ResolveRedirectUri(settings),
                TenantRowId = settings.Id,
                ExpiresAt = DateTimeOffset.UtcNow.Add(FlowLifetime).ToUnixTimeSeconds(),
            };
            string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            string url;
            try
            {
                url = await oidc.BuildAuthorizationUrlAsync(settings, flow.RedirectUri, flow.State, flow.Nonce, challenge, HttpContext.RequestAborted);
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.Net.Http.HttpRequestException)
            {
                logger.LogWarning("Entra ID discovery failed ({Error})", e.GetType().Name);
                return Redirect(LoginPage("unavailable"));
            }

            Response.Cookies.Append(StateCookie, protector.Protect(JsonSerializer.Serialize(flow)), new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Lax, // powrót z Microsoft to nawigacja między witrynami
                MaxAge = FlowLifetime,
                Path = CookiePath(),
                IsEssential = true,
            });
            return Redirect(url);
        }

        /// <summary>Return from Microsoft. Every error ends with the same general message on the sign-in page.</summary>
        [HttpGet("callback")]
        public async Task<IActionResult> Callback([FromQuery] string code, [FromQuery] string state, [FromQuery] string error)
        {
            Response.Headers.CacheControl = "no-store";
            if (state == EntraSetupService.ConsentState && string.IsNullOrEmpty(code))
            {
                // Return from the approval page of the setup (ADR-100): nobody signs in, so nothing is checked or changed here.
                return Redirect(string.IsNullOrEmpty(Request.PathBase) ? "/" : Request.PathBase.Value + "/");
            }

            FlowState flow = ReadFlow();
            Response.Cookies.Delete(StateCookie, new CookieOptions { Path = CookiePath() });

            if (flow == null || string.IsNullOrEmpty(state) || !FixedTimeEquals(flow.State, state))
            {
                await Denied("invalid_state", null);
                return Redirect(LoginPage("denied"));
            }

            if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
            {
                await Denied("provider_error", null);
                return Redirect(LoginPage("denied"));
            }

            DbModel.EntraTenant settings = await entra.GetTenantAsync(flow.TenantRowId, HttpContext.RequestAborted);
            if (settings == null || !settings.IsEnabled)
            {
                return Redirect(LoginPage("denied"));
            }

            EntraIdentityClaims claims = await oidc.RedeemCodeAsync(settings, flow.RedirectUri, code, flow.Verifier, flow.Nonce, HttpContext.RequestAborted);
            if (claims == null)
            {
                await Denied("token_rejected", null);
                return Redirect(LoginPage("denied"));
            }

            EntraSignInResult result = await entra.ResolveUserAsync(claims, HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                await Denied(result.Outcome.ToString(), claims.ObjectId, result.User);
                return Redirect(LoginPage("denied"));
            }

            Guid sessionId = await sessions.CreateAsync(result.User.Id, HttpContext.Connection.RemoteIpAddress?.ToString(), HttpContext.RequestAborted);
            ClaimsPrincipal principal = AppAuth.CreatePrincipal(result.User, sessionId);
            await HttpContext.SignInAsync(AppAuth.Scheme, principal, new AuthenticationProperties { IsPersistent = false });
            await audit.RecordAsync(new AuditEntry(AuditActions.LoginSucceeded)
                .Actor(result.User.Id, result.User.UserName)
                .Target(AuditTargets.User, result.User.Id, result.User.UserName)
                .With("method", "entra"));
            return Redirect(string.IsNullOrEmpty(Request.PathBase) ? "/" : Request.PathBase.Value + "/");
        }

        private async Task Denied(string reason, string objectId, AppUser user = null)
        {
            var entry = new AuditEntry(AuditActions.EntraLoginDenied, AuditOutcome.Denied) { ActorUnknown = true }.With("reason", reason);
            if (!string.IsNullOrEmpty(objectId))
            {
                entry.With("objectId", objectId);
            }

            if (user != null)
            {
                entry.Target(AuditTargets.User, user.Id, user.UserName);
            }

            await audit.RecordAsync(entry);
        }

        private FlowState ReadFlow()
        {
            if (!Request.Cookies.TryGetValue(StateCookie, out string value) || string.IsNullOrEmpty(value))
            {
                return null;
            }

            try
            {
                FlowState flow = JsonSerializer.Deserialize<FlowState>(protector.Unprotect(value));
                return flow != null && flow.ExpiresAt >= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? flow : null;
            }
            catch (Exception e) when (e is CryptographicException || e is JsonException)
            {
                return null;
            }
        }

        private string ResolveRedirectUri(DbModel.EntraTenant settings) =>
            !string.IsNullOrWhiteSpace(settings.RedirectUri)
                ? settings.RedirectUri
                : $"{Request.Scheme}://{Request.Host}{Request.PathBase}/api/account/entra/callback";

        private string CookiePath() => (string.IsNullOrEmpty(Request.PathBase) ? "" : Request.PathBase.Value) + "/api/account/entra";

        private string LoginPage(string error) => (string.IsNullOrEmpty(Request.PathBase) ? "/" : Request.PathBase.Value + "/") + "#/login?entra=" + error;

        private static string RandomToken(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

        private static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static bool FixedTimeEquals(string a, string b) =>
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a ?? string.Empty), Encoding.UTF8.GetBytes(b ?? string.Empty));
    }
}
