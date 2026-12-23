using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSwag.Annotations;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Branding;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-071: publiczna część brandingu. Strona logowania musi znać nazwę instancji i logo, zanim ktokolwiek się zaloguje,
    /// więc te dwa odczyty są anonimowe. Zwracają wyłącznie nazwę, informację o logo i samo logo (obraz oczyszczony przy zapisie).
    /// </summary>
    [Route("api/branding")]
    [ApiController]
    [AllowAnonymous]
    public class BrandingController : ControllerBase
    {
        private readonly BrandingService branding;

        public BrandingController(BrandingService branding)
        {
            this.branding = branding;
        }

        public sealed class PublicBranding
        {
            public string ProductName { get; init; }
            public string DefaultProductName { get; init; }
            public bool IsCustomName { get; init; }
            public bool HasLogo { get; init; }
            public string LogoUrl { get; init; }
        }

        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(PublicBranding), Description = "")]
        public PublicBranding Get()
        {
            Response.Headers.CacheControl = "no-cache";
            BrandingView v = branding.GetView();
            return new PublicBranding
            {
                ProductName = v.ProductName,
                DefaultProductName = v.DefaultProductName,
                IsCustomName = v.IsCustomName,
                HasLogo = v.HasLogo,
                LogoUrl = v.LogoUrl,
            };
        }

        /// <summary>Own logo of the instance (404 when the default logo is used).</summary>
        [HttpGet("logo")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(FileResult), Description = "")]
        public IActionResult GetLogo()
        {
            BrandingLogo logo = branding.GetLogo();
            if (logo == null)
            {
                return NotFound();
            }

            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            Response.Headers.CacheControl = "public, max-age=3600";
            return File(logo.Content, logo.ContentType);
        }
    }

    /// <summary>
    /// ADR-071: zmiana brandingu (nazwa instancji, logo, przywrócenie domyślnego). Wyłącznie administrator w sesji
    /// przeglądarki; token API nie zmienia wyglądu serwera. Do audytu trafiają nazwa, rozmiar, typ i skrót logo, nie jego treść.
    /// Kody: 400 nieprawidłowa nazwa albo plik (<c>errors</c>), 409 ustawienia tej instancji są tylko do odczytu, 413 plik za duży.
    /// </summary>
    [Route("api/admin/branding")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminBrandingController : ControllerBase
    {
        public const long MaxRequestBytes = BrandingService.MaxLogoBytes + 16 * 1024;

        private readonly BrandingService branding;
        private readonly IAuditLog audit;

        public AdminBrandingController(BrandingService branding, IAuditLog audit = null)
        {
            this.branding = branding;
            this.audit = audit ?? NullAuditLog.Instance;
        }

        public sealed class BrandingNameRequest
        {
            /// <summary>New name of the instance; empty restores the default name.</summary>
            public string InstanceName { get; set; }
        }

        public sealed class BrandingLogoForm
        {
            public IFormFile File { get; set; }
        }

        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BrandingView), Description = "")]
        public BrandingView Get()
        {
            Response.Headers.CacheControl = "no-store";
            return branding.GetView();
        }

        [HttpPut("name")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BrandingView), Description = "")]
        public async Task<IActionResult> PutName([FromBody] BrandingNameRequest request)
        {
            if (request?.InstanceName == null)
            {
                // QA-O4: a body with a misspelt or missing property used to reset the name silently; resetting needs an explicit "".
                return BadRequest(new { errors = new[] { "Send \"instanceName\" (an empty string restores the default name)." } });
            }

            BrandingResult result = branding.SetName(request.InstanceName);
            await audit.RecordAsync(new AuditEntry(AuditActions.BrandingNameChanged, result.Succeeded ? AuditOutcome.Success : AuditOutcome.Failure)
                .Target(AuditTargets.Branding, "name", "Instance name")
                .With("instanceName", result.View?.IsCustomName == true ? result.View.ProductName : null));
            return Respond(result);
        }

        [HttpPost("logo")]
        [RequestSizeLimit(MaxRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BrandingView), Description = "")]
        public async Task<IActionResult> PostLogo([FromForm] BrandingLogoForm form)
        {
            IFormFile file = form?.File;
            if (file == null || file.Length == 0)
            {
                return BadRequest(new { errors = new[] { "Choose a logo file." } });
            }

            if (file.Length > BrandingService.MaxLogoBytes)
            {
                return StatusCode(StatusCodes.Status413PayloadTooLarge, new { errors = new[] { $"The logo can be at most {BrandingService.MaxLogoBytes / 1024} KB." } });
            }

            byte[] data;
            using (var stream = new MemoryStream((int)file.Length))
            {
                await file.CopyToAsync(stream, HttpContext.RequestAborted);
                data = stream.ToArray();
            }

            BrandingResult result = branding.SetLogo(data);
            await audit.RecordAsync(new AuditEntry(AuditActions.BrandingLogoSet, result.Succeeded ? AuditOutcome.Success : AuditOutcome.Failure)
                .Target(AuditTargets.Branding, "logo", "Logo")
                .With("bytes", data.Length)
                .With("sha256", BrandingService.Sha256(data)));
            return Respond(result);
        }

        [HttpDelete("logo")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BrandingView), Description = "")]
        public async Task<IActionResult> DeleteLogo()
        {
            BrandingResult result = branding.RemoveLogo();
            await audit.RecordAsync(new AuditEntry(AuditActions.BrandingLogoRemoved, result.Succeeded ? AuditOutcome.Success : AuditOutcome.Failure)
                .Target(AuditTargets.Branding, "logo", "Logo"));
            return Respond(result);
        }

        /// <summary>Restores the default name and logo.</summary>
        [HttpDelete]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BrandingView), Description = "")]
        public async Task<IActionResult> Reset()
        {
            BrandingResult result = branding.Reset();
            await audit.RecordAsync(new AuditEntry(AuditActions.BrandingReset, result.Succeeded ? AuditOutcome.Success : AuditOutcome.Failure)
                .Target(AuditTargets.Branding, "all", "Branding"));
            return Respond(result);
        }

        private IActionResult Respond(BrandingResult result)
        {
            Response.Headers.CacheControl = "no-store";
            if (result.Succeeded)
            {
                return Ok(result.View);
            }

            var body = new { errors = result.Errors };
            return result.NotEditable ? Conflict(body) : BadRequest(body);
        }
    }
}
