using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NSwag.Annotations;
using Huherko.FakeSmtp.Server.Entra;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-063: ustawienia Entra ID i powiązania kont. Wyłącznie administrator w sesji przeglądarki (jak reguły relay).
    /// Sekret klienta nie jest ustawiany ani zwracany przez API; pochodzi z konfiguracji serwera.
    /// </summary>
    [Route("api/admin/entra")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminEntraController : ControllerBase
    {
        private readonly IEntraSignInService entra;
        private readonly IEntraOidcClient oidc;

        public AdminEntraController(IEntraSignInService entra, IEntraOidcClient oidc)
        {
            this.entra = entra;
            this.oidc = oidc;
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

        /// <summary>Sprawdza, czy dokument OpenID Connect dzierżawcy da się pobrać (nic nie zmienia).</summary>
        [HttpPost("test")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(EntraTestResult), Description = "")]
        public async Task<EntraTestResult> Test()
        {
            string error = await oidc.CheckDiscoveryAsync(await entra.GetSettingsAsync(HttpContext.RequestAborted), HttpContext.RequestAborted);
            return new EntraTestResult { Succeeded = error == null, Message = error ?? "The OpenID Connect discovery document was retrieved." };
        }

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
