using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSwag.Annotations;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Entra;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-063, ADR-072: ustawienia Entra ID, dzierżawcy (wielu) i powiązania kont. Wyłącznie administrator w sesji przeglądarki (jak reguły relay).
    /// Sekrety klientów nie są ustawiane ani zwracane przez API; pochodzą z konfiguracji serwera.
    /// </summary>
    [Route("api/admin/entra")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminEntraController : ControllerBase
    {
        private readonly IEntraSignInService entra;
        private readonly IEntraOidcClient oidc;
        private readonly IEntraSetupService setup;

        public AdminEntraController(IEntraSignInService entra, IEntraOidcClient oidc, IEntraSetupService setup)
        {
            this.entra = entra;
            this.oidc = oidc;
            this.setup = setup;
        }

        public sealed class EntraTestResult
        {
            public bool Succeeded { get; set; }

            public string Message { get; set; }
        }

        [HttpGet("settings")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraSettingsView), Description = "")]
        public Task<EntraSettingsView> GetSettings() => entra.GetSettingsViewAsync(HttpContext.RequestAborted);

        [HttpPut("settings")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraSettingsView), Description = "")]
        public async Task<IActionResult> PutSettings([FromBody] EntraSettingsInput input)
        {
            var result = await entra.UpdateSettingsAsync(input, HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Value) : BadRequest(new { errors = result.Errors });
        }

        [HttpGet("tenants")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(IReadOnlyList<EntraTenantView>), Description = "")]
        public Task<IReadOnlyList<EntraTenantView>> ListTenants() => entra.ListTenantViewsAsync(HttpContext.RequestAborted);

        [HttpPost("tenants")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraTenantView), Description = "")]
        public async Task<IActionResult> CreateTenant([FromBody] EntraTenantInput input)
        {
            // R4-P02: a new tenant gets a fixed redirect address, so sign-in does not depend on the Host header of each request.
            // Existing tenants without one are left alone: they may be used under more than one registered address.
            if (input != null && string.IsNullOrWhiteSpace(input.RedirectUri))
            {
                input.RedirectUri = SuggestedRedirectUri(Request);
            }

            var result = await entra.CreateTenantAsync(input, HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Value) : BadRequest(new { errors = result.Errors });
        }

        /// <summary>The callback under the address the administrator is using, or null when Microsoft would not accept it (http outside localhost).</summary>
        internal static string SuggestedRedirectUri(HttpRequest request) =>
            request.IsHttps || string.Equals(request.Host.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                ? $"{request.Scheme}://{request.Host}{request.PathBase}/api/account/entra/callback"
                : null;

        [HttpPut("tenants/{id}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraTenantView), Description = "")]
        public async Task<IActionResult> UpdateTenant(Guid id, [FromBody] EntraTenantInput input)
        {
            var result = await entra.UpdateTenantAsync(id, input, HttpContext.RequestAborted);
            if (result.NotFound)
            {
                return NotFound();
            }

            return result.Succeeded ? Ok(result.Value) : BadRequest(new { errors = result.Errors });
        }

        [HttpDelete("tenants/{id}")]
        public async Task<IActionResult> DeleteTenant(Guid id)
        {
            var result = await entra.DeleteTenantAsync(id, HttpContext.RequestAborted);
            if (result.NotFound)
            {
                return NotFound();
            }

            return result.Succeeded ? NoContent() : BadRequest(new { errors = result.Errors });
        }

        /// <summary>Checks whether the OpenID Connect document of the tenant can be downloaded (changes nothing).</summary>
        [HttpPost("tenants/{id}/test")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraTestResult), Description = "")]
        public async Task<IActionResult> Test(Guid id)
        {
            EntraTenant tenant = await entra.GetTenantAsync(id, HttpContext.RequestAborted);
            if (tenant == null)
            {
                return NotFound();
            }

            string error = await oidc.CheckDiscoveryAsync(tenant, HttpContext.RequestAborted);
            return Ok(new EntraTestResult { Succeeded = error == null, Message = error ?? "The OpenID Connect discovery document was retrieved." });
        }

        /// <summary>What the setup dialog needs: the redirect URI and whether the sign-in with a code is available.</summary>
        [HttpGet("setup")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraSetupInfo), Description = "")]
        public EntraSetupInfo GetSetup() => new() { CodeSignInAvailable = setup.IsAvailable, RedirectUri = SuggestedRedirectUri(Request) };

        /// <summary>Starts the automatic setup: returns the code that the administrator types at Microsoft.</summary>
        [HttpPost("setup")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraSetupStarted), Description = "")]
        public async Task<IActionResult> StartSetup([FromBody] EntraSetupInput input)
        {
            var result = await setup.StartAsync(ActorId, input, HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Value) : BadRequest(new { errors = result.Errors });
        }

        /// <summary>Progress of the setup. After the sign-in at Microsoft this call creates the application and the tenant.</summary>
        [HttpPost("setup/{id}/progress")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraSetupProgress), Description = "")]
        public async Task<IActionResult> SetupProgress(Guid id)
        {
            var result = await setup.PollAsync(ActorId, id, HttpContext.RequestAborted);
            if (result.NotFound)
            {
                return NotFound();
            }

            return result.Succeeded ? Ok(result.Value) : BadRequest(new { errors = result.Errors });
        }

        /// <summary>Forgets a running setup.</summary>
        [HttpDelete("setup/{id}")]
        public IActionResult CancelSetup(Guid id)
        {
            setup.Cancel(ActorId, id);
            return NoContent();
        }

        private Guid ActorId => AppAuth.GetUserId(User) ?? Guid.Empty;

        [HttpGet("links")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(IReadOnlyList<EntraLinkView>), Description = "")]
        public Task<IReadOnlyList<EntraLinkView>> ListLinks() => entra.ListLinksAsync(HttpContext.RequestAborted);

        [HttpPut("links/{userId}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraLinkView), Description = "")]
        public async Task<IActionResult> PutLink(Guid userId, [FromBody] EntraLinkInput input)
        {
            var result = await entra.SetLinkAsync(userId, input, HttpContext.RequestAborted);
            if (result.NotFound)
            {
                return NotFound();
            }

            return result.Succeeded ? Ok(result.Value) : BadRequest(new { errors = result.Errors });
        }

        [HttpDelete("links/{userId}")]
        public async Task<IActionResult> DeleteLink(Guid userId) =>
            await entra.RemoveLinkAsync(userId, HttpContext.RequestAborted) ? NoContent() : NotFound();
    }
}
