using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// O2 (ADR-042): <c>Authorization: Bearer fakesmtp_…</c>. Token działa w imieniu właściciela (jego rola, uprawnienia
    /// i ACL, wczytane z bazy przy każdym żądaniu). Bez cookie, więc bez antiforgery (<see cref="CookieAntiforgeryFilter"/>
    /// sprawdza tylko tożsamość cookie).
    /// </summary>
    public class ApiTokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public ApiTokenAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            string header = Request.Headers.Authorization;
            if (string.IsNullOrEmpty(header) || !header.StartsWith("Bearer ", System.StringComparison.OrdinalIgnoreCase))
            {
                return AuthenticateResult.NoResult();
            }

            string token = header.Substring("Bearer ".Length).Trim();
            var tokens = Context.RequestServices.GetRequiredService<IApiTokenService>();
            ApiTokenValidation result = await tokens.ValidateAsync(token, Context.RequestAborted);
            if (!result.Succeeded)
            {
                return AuthenticateResult.Fail("Invalid, expired or revoked API token.");
            }

            var principal = AppAuth.CreateTokenPrincipal(result.User, result.TokenId);
            return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = 401;
            Response.Headers.WWWAuthenticate = "Bearer realm=\"Huherko FakeSMTP\"";
            return Task.CompletedTask;
        }

        protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = 403;
            return Task.CompletedTask;
        }
    }
}
