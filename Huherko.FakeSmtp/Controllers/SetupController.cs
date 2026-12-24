using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Strona /setup do utworzenia pierwszego administratora (ADR-004 pkt 2-3).
    /// Działa tylko, gdy bootstrap jest otwarty; potem zawsze 404. Utworzenie konta wymaga
    /// żądania z loopback (bez nagłówków proxy, z hostem localhost/IP loopback, co chroni przed
    /// DNS rebinding) albo poprawnego jednorazowego tokenu. Formularz chroniony antiforgery,
    /// bo inaczej obca strona otwarta w przeglądarce na tym komputerze mogłaby wysłać POST na localhost.
    /// Celowo strona serwerowa, nie SPA: nie zależy od logowania Web UI (etap 3c).
    /// </summary>
    [AllowAnonymous]
    [IgnoreAntiforgeryToken] // antiforgery sprawdzane w akcji (formularz)
    [ApiExplorerSettings(IgnoreApi = true)]
    [Route("setup")]
    public class SetupController : ControllerBase
    {
        private static readonly string[] ProxyHeaders = { "X-Forwarded-For", "X-Forwarded-Host", "Forwarded", "X-Real-IP" };

        private readonly IAdminBootstrapService bootstrapService;
        private readonly IBootstrapTokenStore tokenStore;
        private readonly IAntiforgery antiforgery;

        public SetupController(IAdminBootstrapService bootstrapService, IBootstrapTokenStore tokenStore, IAntiforgery antiforgery)
        {
            this.bootstrapService = bootstrapService;
            this.tokenStore = tokenStore;
            this.antiforgery = antiforgery;
        }

        [HttpGet]
        public async Task<IActionResult> Get()
        {
            if (!await bootstrapService.IsBootstrapOpenAsync(HttpContext.RequestAborted))
            {
                return NotFound();
            }

            return Page(StatusCodes.Status200OK, login: null, errors: null);
        }

        [HttpPost]
        [Consumes("application/x-www-form-urlencoded")]
        public async Task<IActionResult> Post([FromForm] string login, [FromForm] string password,
            [FromForm] string confirmPassword, [FromForm] string token)
        {
            if (!await bootstrapService.IsBootstrapOpenAsync(HttpContext.RequestAborted))
            {
                return NotFound();
            }

            if (!await antiforgery.IsRequestValidAsync(HttpContext))
            {
                return Page(StatusCodes.Status400BadRequest, login,
                    new[] { "The form has expired or comes from another site. Refresh the page and try again." });
            }

            if (!IsLocalRequest(HttpContext) && !tokenStore.Validate(token))
            {
                return Page(StatusCodes.Status403Forbidden, login,
                    new[] { $"From another computer the account can only be created with a valid one-time token from the file {tokenStore.FilePath} on the server." });
            }

            var result = await bootstrapService.CreateFirstAdministratorAsync(login, password, confirmPassword, "web",
                HttpContext.RequestAborted);

            switch (result.Outcome)
            {
                case BootstrapOutcome.Created:
                    return Html(StatusCodes.Status200OK,
                        "<h1>Administrator created</h1>" +
                        $"<p>Account <strong>{Encode(login.Trim())}</strong> has the Administrator role. Bootstrap has been closed permanently; this page will no longer be available.</p>" +
                        "<p><a href=\"./\">Go to sign-in</a></p>");
                case BootstrapOutcome.Closed:
                    return NotFound();
                default:
                    return Page(StatusCodes.Status400BadRequest, login, result.Errors);
            }
        }

        /// <summary>
        /// Żądanie lokalne: adres zdalny loopback, brak nagłówków reverse proxy i nagłówek Host
        /// wskazujący na localhost/IP loopback. Celowo bez ForwardedHeaders (ryzyko z ADR-004).
        /// </summary>
        public static bool IsLocalRequest(HttpContext context)
        {
            IPAddress remote = context.Connection.RemoteIpAddress;
            if (remote == null)
            {
                return false;
            }

            if (remote.IsIPv4MappedToIPv6)
            {
                remote = remote.MapToIPv4();
            }

            if (!IPAddress.IsLoopback(remote))
            {
                return false;
            }

            if (ProxyHeaders.Any(h => context.Request.Headers.ContainsKey(h)))
            {
                return false;
            }

            string host = context.Request.Host.Host;
            if (string.IsNullOrEmpty(host))
            {
                return false;
            }

            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IPAddress.TryParse(host.Trim('[', ']'), out var hostIp) && IPAddress.IsLoopback(hostIp);
        }

        private IActionResult Page(int statusCode, string login, IEnumerable<string> errors)
        {
            bool local = IsLocalRequest(HttpContext);
            AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(HttpContext);

            var sb = new StringBuilder();
            sb.Append("<h1>Create the first administrator</h1>");
            sb.Append($"<p>Password: at least {PasswordPolicy.MinimumLength} characters; it cannot be trivial or contain the login.</p>");

            var errorList = errors?.ToList();
            if (errorList is { Count: > 0 })
            {
                sb.Append("<ul class=\"errors\" role=\"alert\">");
                foreach (var e in errorList)
                {
                    sb.Append("<li>").Append(Encode(e)).Append("</li>");
                }

                sb.Append("</ul>");
            }

            sb.Append("<form method=\"post\" autocomplete=\"off\">");
            sb.Append($"<input type=\"hidden\" name=\"{Encode(tokens.FormFieldName)}\" value=\"{Encode(tokens.RequestToken)}\">");
            if (!local)
            {
                sb.Append("<label for=\"token\">Bootstrap Token</label>");
                sb.Append("<input id=\"token\" name=\"token\" type=\"password\" required autocomplete=\"off\">");
                sb.Append($"<p class=\"hint\">Remote connection: paste the token from the file <code>{Encode(tokenStore.FilePath)}</code> on the server.</p>");
            }

            sb.Append("<label for=\"login\">Administrator Login</label>");
            sb.Append($"<input id=\"login\" name=\"login\" required maxlength=\"{AdminBootstrapService.MaxLoginLength}\" autocomplete=\"username\" value=\"{Encode(login ?? string.Empty)}\">");
            sb.Append("<label for=\"password\">Password</label>");
            sb.Append($"<input id=\"password\" name=\"password\" type=\"password\" required minlength=\"{PasswordPolicy.MinimumLength}\" maxlength=\"{PasswordPolicy.MaximumLength}\" autocomplete=\"new-password\">");
            sb.Append("<label for=\"confirmPassword\">Confirm Password</label>");
            sb.Append($"<input id=\"confirmPassword\" name=\"confirmPassword\" type=\"password\" required minlength=\"{PasswordPolicy.MinimumLength}\" maxlength=\"{PasswordPolicy.MaximumLength}\" autocomplete=\"new-password\">");
            sb.Append("<button type=\"submit\">Create administrator</button>");
            sb.Append("</form>");

            return Html(statusCode, sb.ToString());
        }

        private IActionResult Html(int statusCode, string body)
        {
            var headers = Response.Headers;
            headers.CacheControl = "no-cache, no-store"; // the same value as the antiforgery service sets
            headers["X-Frame-Options"] = "DENY";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers.ContentSecurityPolicy =
                "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

            string html = "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
                          "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
                          "<title>" + Server.ProductBranding.ProductName + " - setup</title><style>" +
                          "body{font-family:system-ui,sans-serif;max-width:28rem;margin:3rem auto;padding:0 1rem;color:#222;background:#fff}" +
                          "label{display:block;margin-top:1rem;font-weight:600}input{width:100%;padding:.5rem;box-sizing:border-box}" +
                          "button{margin-top:1.5rem;padding:.6rem 1.2rem}.errors{color:#b00020}.hint{font-size:.85rem;color:#555}" +
                          "</style></head><body>" + body +
                          "<p class=\"hint\">" + Server.ProductBranding.UpstreamAttribution + "</p></body></html>";

            return new ContentResult
            {
                StatusCode = statusCode,
                ContentType = "text/html; charset=utf-8",
                Content = html,
            };
        }

        private static string Encode(string value) => HtmlEncoder.Default.Encode(value ?? string.Empty);
    }
}
