using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Tls;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Certyfikat TLS z panelu administratora (ADR-047). Wyłącznie Administrator (sesja albo token API administratora);
    /// zmiany wymagają nagłówka antiforgery przy sesji cookie (globalny filtr).
    /// Hasło PFX przychodzi tylko w treści multipart, nie jest zapisywane, logowane ani zwracane; do audytu trafiają
    /// wyłącznie publiczne dane certyfikatu (temat, odcisk, ważność).
    /// Kody: 400 plik nie przeszedł sprawdzenia (<c>errors</c>), 409 ustawienia zablokowane, 413 plik za duży.
    /// </summary>
    [Route("api/admin/tls-certificate")]
    [ApiController]
    [Authorize(Policy = AppAuth.AdminOnlyPolicy)]
    public class AdminTlsCertificateController : ControllerBase
    {
        /// <summary>Limit całego żądania multipart (plik + hasło + nagłówki części).</summary>
        public const long MaxRequestBytes = ManagedTlsCertificateService.MaxFileBytes + 16 * 1024;

        private readonly ManagedTlsCertificateService certificates;
        private readonly IAuditLog audit;

        public AdminTlsCertificateController(ManagedTlsCertificateService certificates, IAuditLog audit = null)
        {
            this.certificates = certificates;
            this.audit = audit ?? NullAuditLog.Instance;
        }

        /// <summary>
        /// Current TLS certificate of the server: source, subject, issuer, validity, thumbprint, DNS names, warnings.
        /// </summary>
        [HttpGet]
        public TlsCertificateStatus Get()
        {
            NoStore();
            return certificates.GetStatus();
        }

        /// <summary>Checks a PFX file (fields file, password) without any change.</summary>
        [HttpPost("validate")]
        [RequestSizeLimit(MaxRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
        public async Task<ActionResult<TlsCertificateUploadResult>> Validate([FromForm] TlsCertificateUploadForm form)
        {
            NoStore();
            byte[] pfx = await ReadAsync(form?.File);
            try
            {
                if (pfx == null)
                {
                    return TooLarge();
                }

                var result = certificates.Validate(pfx, form?.Password);
                return result.Valid ? Ok(result) : BadRequest(result);
            }
            finally
            {
                Clear(pfx);
            }
        }

        /// <summary>
        /// Uploads a PFX and makes it the certificate of the server (the SMTP/IMAP servers restart with the new
        /// certificate).
        /// </summary>
        [HttpPost]
        [RequestSizeLimit(MaxRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
        public async Task<ActionResult<TlsCertificateUploadResult>> Upload([FromForm] TlsCertificateUploadForm form)
        {
            NoStore();
            if (!certificates.CanUpload)
            {
                return Conflict(Problem409());
            }

            byte[] pfx = await ReadAsync(form?.File);
            try
            {
                if (pfx == null)
                {
                    return TooLarge();
                }

                TlsCertificateUploadResult result;
                TlsCertificateStatus previous;
                TlsCertificateStatus current;
                try
                {
                    result = certificates.Apply(pfx, form?.Password, out previous, out current);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException)
                {
                    Serilog.Log.ForContext<AdminTlsCertificateController>().Error(e, "Saving the uploaded TLS certificate failed");
                    await audit.RecordAsync(new AuditEntry(AuditActions.TlsCertificateReplaced, AuditOutcome.Failure)
                        .Target(AuditTargets.TlsCertificate, "server", "TLS certificate")
                        .With("error", e.GetType().Name));
                    return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
                    {
                        Status = StatusCodes.Status500InternalServerError,
                        Title = "The certificate could not be saved in the data directory. See the server log.",
                    });
                }

                if (!result.Valid)
                {
                    // Nieudana próba zmiany też jest śladem w audycie (bez hasła i bez treści pliku).
                    await audit.RecordAsync(new AuditEntry(AuditActions.TlsCertificateReplaced, AuditOutcome.Failure)
                        .Target(AuditTargets.TlsCertificate, "server", "TLS certificate")
                        .With("subject", result.Certificate?.Subject)
                        .With("thumbprint", result.Certificate?.Thumbprint)
                        .With("errors", result.Errors.ToList()));
                    return BadRequest(result);
                }

                await audit.RecordAsync(new AuditEntry(AuditActions.TlsCertificateReplaced)
                    .Target(AuditTargets.TlsCertificate, "server", "TLS certificate")
                    .With("subject", result.Certificate.Subject)
                    .With("issuer", result.Certificate.Issuer)
                    .With("thumbprint", result.Certificate.Thumbprint)
                    .With("notAfter", result.Certificate.NotAfter)
                    .With("previousSource", previous.Source)
                    .With("previousThumbprint", previous.Certificate?.Thumbprint)
                    .With("warnings", result.Warnings.ToList()));
                Serilog.Log.ForContext<AdminTlsCertificateController>().Information(
                    "TLS certificate replaced in the admin panel by {User}: {Subject} ({Thumbprint}), valid until {NotAfter:u}",
                    User?.Identity?.Name, result.Certificate.Subject, result.Certificate.Thumbprint, result.Certificate.NotAfter);

                return Ok(result with { Status = current });
            }
            finally
            {
                Clear(pfx);
            }
        }

        /// <summary>
        /// Removes the certificate that was uploaded in the panel; the server returns to the certificate of the
        /// installer/configuration or to a self-signed one.
        /// </summary>
        [HttpDelete]
        public async Task<ActionResult<TlsCertificateStatus>> Restore()
        {
            NoStore();
            if (!certificates.CanUpload)
            {
                return Conflict(Problem409());
            }

            bool changed = certificates.Restore(out TlsCertificateStatus previous, out TlsCertificateStatus current);
            if (changed)
            {
                await audit.RecordAsync(new AuditEntry(AuditActions.TlsCertificateRestored)
                    .Target(AuditTargets.TlsCertificate, "server", "TLS certificate")
                    .With("previousThumbprint", previous.Certificate?.Thumbprint)
                    .With("previousSubject", previous.Certificate?.Subject)
                    .With("source", current.Source)
                    .With("thumbprint", current.Certificate?.Thumbprint));
                Serilog.Log.ForContext<AdminTlsCertificateController>().Information(
                    "TLS certificate uploaded in the admin panel removed by {User}; server uses {Source} certificate", User?.Identity?.Name, current.Source);
            }

            return Ok(current);
        }

        /// <summary>
        /// HTTPS for the panel with the certificate of the server, and the redirect from http to https. 400 with errors
        /// when a condition is not met (nothing is saved); restartRequired after an https address was added to Urls.
        /// Switching off (enabled=false) is always possible and takes the change back.
        /// </summary>
        [HttpPut("web")]
        public async Task<ActionResult<WebHttpsResult>> SetWeb([FromBody] WebHttpsChange change)
        {
            NoStore();
            if (change == null)
            {
                return BadRequest(new WebHttpsResult { Errors = new[] { "Missing request body." } });
            }

            if (!certificates.CanUpload)
            {
                return Conflict(Problem409());
            }

            WebHttpsResult result;
            TlsCertificateStatus previous;
            try
            {
                result = certificates.ApplyWebHttps(change, out previous);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Serilog.Log.ForContext<AdminTlsCertificateController>().Error(e, "Saving the web panel HTTPS settings failed");
                return StatusCode(StatusCodes.Status500InternalServerError, new ProblemDetails
                {
                    Status = StatusCodes.Status500InternalServerError,
                    Title = "The settings could not be saved in the data directory. See the server log.",
                });
            }

            await audit.RecordAsync(new AuditEntry(AuditActions.WebHttpsChanged, result.Applied ? AuditOutcome.Success : AuditOutcome.Failure)
                .Target(AuditTargets.TlsCertificate, "web", "Web panel HTTPS")
                .With("previousHttps", previous.WebHttps)
                .With("previousRedirect", previous.WebHttpsRedirect)
                .With("https", result.Status?.WebHttps)
                .With("redirect", result.Status?.WebHttpsRedirect)
                .With("restartRequired", result.RestartRequired)
                .With("errors", result.Errors.ToList()));
            if (!result.Applied)
            {
                return BadRequest(result);
            }

            Serilog.Log.ForContext<AdminTlsCertificateController>().Information(
                "Web panel HTTPS changed by {User}: https={Https}, redirect={Redirect}, restart required={Restart}",
                User?.Identity?.Name, result.Status.WebHttps, result.Status.WebHttpsRedirect, result.RestartRequired);
            return Ok(result);
        }

        private static async Task<byte[]> ReadAsync(IFormFile file)
        {
            if (file == null || file.Length == 0)
            {
                return Array.Empty<byte>();
            }

            if (file.Length > ManagedTlsCertificateService.MaxFileBytes)
            {
                return null;
            }

            using var stream = new MemoryStream((int)file.Length);
            await file.CopyToAsync(stream);
            return stream.ToArray();
        }

        private static void Clear(byte[] bytes)
        {
            if (bytes != null)
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }

        private ActionResult TooLarge() => StatusCode(StatusCodes.Status413PayloadTooLarge, new TlsCertificateUploadResult
        {
            Valid = false,
            Errors = new[] { $"The file is too large (limit {ManagedTlsCertificateService.MaxFileBytes / 1024} KB)." },
        });

        private static ProblemDetails Problem409() => new()
        {
            Status = StatusCodes.Status409Conflict,
            Title = "Settings are locked (LockSettings, --nousersettings or read-only data directory), so the certificate cannot be changed here.",
        };

        private void NoStore()
        {
            Response.Headers.CacheControl = "no-store";
        }
    }

    /// <summary>Formularz multipart: plik PFX i jego hasło (puste dla PFX bez hasła).</summary>
    public class TlsCertificateUploadForm
    {
        public IFormFile File { get; set; }

        public string Password { get; set; }
    }
}
