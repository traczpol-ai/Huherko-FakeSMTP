using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NSwag.Annotations;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-064: eksport wiadomości (EML, MSG, CSV, XLSX i kolejne formaty) jako zadania w tle. Każdy widzi i pobiera wyłącznie własne
    /// zadania; wiadomości w eksporcie pochodzą z zakresu użytkownika (ACL, grupy, jawne dostępy, indywidualne foldery).
    /// Dostępne dla sesji przeglądarki i tokenów API.
    /// </summary>
    [Route("api/exports")]
    [ApiController]
    [Authorize]
    public class ExportsController : ControllerBase
    {
        private readonly IExportJobService exports;

        public ExportsController(IExportJobService exports)
        {
            this.exports = exports;
        }

        private Guid CurrentUser() => AppAuth.GetUserId(User) ?? throw new UnauthorizedAccessException();

        public sealed class ExportOptionsInfo
        {
            public string[] Permissions { get; set; }

            public string[] Formats { get; set; }

            public List<ExportColumnInfo> Columns { get; set; }
        }

        /// <summary>Formaty dozwolone dla wywołującego i słownik kolumn dla CSV i XLSX.</summary>
        [HttpGet("options")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ExportOptionsInfo), Description = "")]
        public async Task<ExportOptionsInfo> Options()
        {
            ExportFormats flags = await exports.GetPermissionsAsync(CurrentUser(), HttpContext.RequestAborted);
            return new ExportOptionsInfo
            {
                Permissions = ExportFormatNames.ToNames(flags),
                Formats = ExportFormatNames.ToNames(flags & ExportFormatNames.AllFormats).Select(n => n.Substring("EXPORT_".Length).ToLowerInvariant()).ToArray(),
                Columns = ExportColumns.All.Select(c => new ExportColumnInfo { Key = c.Key, Label = c.Label, IsDefault = c.IsDefault }).ToList(),
            };
        }

        /// <summary>Tworzy zadanie eksportu (202). Zakres: selected, folders, search albo all.</summary>
        [HttpPost]
        [SwaggerResponse(System.Net.HttpStatusCode.Accepted, typeof(ExportJobView), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.BadRequest, typeof(void), Description = "Invalid request")]
        [SwaggerResponse(System.Net.HttpStatusCode.Forbidden, typeof(void), Description = "Missing EXPORT_* permission")]
        public async Task<IActionResult> Create([FromBody] ExportJobRequest request)
        {
            ExportServiceResult<ExportJobView> result = await exports.CreateAsync(CurrentUser(), request, HttpContext.RequestAborted);
            return ToResult(result, view => AcceptedAtAction(nameof(Get), new { id = view.Id }, view));
        }

        /// <summary>Historia własnych eksportów (ostatnie 50).</summary>
        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(IReadOnlyList<ExportJobView>), Description = "")]
        public async Task<IReadOnlyList<ExportJobView>> List() => await exports.ListAsync(CurrentUser(), HttpContext.RequestAborted);

        /// <summary>Status zadania: postęp, liczniki, błędy.</summary>
        [HttpGet("{id}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ExportJobView), Description = "")]
        public async Task<IActionResult> Get(Guid id)
        {
            ExportJobView view = await exports.GetAsync(CurrentUser(), id, HttpContext.RequestAborted);
            return view == null ? NotFound() : Ok(view);
        }

        /// <summary>Pobiera gotowy plik. Inny użytkownik dostaje 404, tak jak dla nieistniejącego zadania.</summary>
        [HttpGet("{id}/download")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(Microsoft.AspNetCore.Mvc.FileResult), Description = "")]
        public async Task<IActionResult> Download(Guid id)
        {
            var file = await exports.OpenDownloadAsync(CurrentUser(), id, HttpContext.RequestAborted);
            if (file == null)
            {
                return NotFound();
            }

            Response.Headers.CacheControl = "no-store";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(file.Value.Stream, file.Value.ContentType, file.Value.FileName);
        }

        /// <summary>Anuluje zadanie w toku albo usuwa zakończone zadanie wraz z plikiem.</summary>
        [HttpDelete("{id}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ExportJobView), Description = "")]
        public async Task<IActionResult> Delete(Guid id)
        {
            ExportJobView view = await exports.CancelOrDeleteAsync(CurrentUser(), id, HttpContext.RequestAborted);
            return view == null ? NotFound() : Ok(view);
        }

        /// <summary>Szablony użytkownika oraz globalne.</summary>
        [HttpGet("templates")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(IReadOnlyList<ExportTemplateView>), Description = "")]
        public async Task<IReadOnlyList<ExportTemplateView>> Templates() => await exports.ListTemplatesAsync(CurrentUser(), HttpContext.RequestAborted);

        [HttpPost("templates")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ExportTemplateView), Description = "")]
        public async Task<IActionResult> CreateTemplate([FromBody] ExportTemplateInput input) =>
            ToResult(await exports.SaveTemplateAsync(CurrentUser(), User.IsInRole(Role.AdministratorName), null, input, HttpContext.RequestAborted), Ok);

        [HttpPut("templates/{id}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ExportTemplateView), Description = "")]
        public async Task<IActionResult> UpdateTemplate(Guid id, [FromBody] ExportTemplateInput input) =>
            ToResult(await exports.SaveTemplateAsync(CurrentUser(), User.IsInRole(Role.AdministratorName), id, input, HttpContext.RequestAborted), Ok);

        [HttpDelete("templates/{id}")]
        public async Task<IActionResult> DeleteTemplate(Guid id) =>
            await exports.DeleteTemplateAsync(CurrentUser(), User.IsInRole(Role.AdministratorName), id, HttpContext.RequestAborted) ? NoContent() : NotFound();

        private IActionResult ToResult<T>(ExportServiceResult<T> result, Func<T, IActionResult> ok)
        {
            switch (result.Outcome)
            {
                case ExportServiceOutcome.Ok:
                    return ok(result.Value);
                case ExportServiceOutcome.Forbidden:
                    return StatusCode(Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden, new { errors = result.Errors });
                case ExportServiceOutcome.NotFound:
                    return NotFound();
                default:
                    return BadRequest(new { errors = result.Errors });
            }
        }

    }
}
