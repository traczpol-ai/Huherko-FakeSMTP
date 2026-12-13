using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// O2 (ADR-042): własne tokeny API. Tylko z sesji przeglądarki (cookie + antiforgery): token nie może wydać
    /// ani unieważnić tokenu. Pełny token jest zwracany wyłącznie w odpowiedzi na utworzenie.
    /// </summary>
    [Route("api/account/tokens")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveUserPolicy)]
    public class AccountTokensController : ControllerBase
    {
        private readonly IApiTokenService tokens;

        public AccountTokensController(IApiTokenService tokens)
        {
            this.tokens = tokens;
        }

        public class CreateTokenRequest
        {
            public string Name { get; set; }

            /// <summary>Ważność w dniach (1–365, domyślnie 90).</summary>
            public int? ExpiresInDays { get; set; }
        }

        public class CreatedToken
        {
            public ApiTokenView Token { get; set; }

            /// <summary>Pełny token, pokazywany jeden raz.</summary>
            public string Value { get; set; }
        }

        /// <summary>ADR-077: długość i ważność ustalone przez administratora (formularz tworzenia pokazuje limity).</summary>
        [HttpGet("settings")]
        public async Task<ApiTokenSettingsView> GetSettings() => await tokens.GetSettingsAsync(HttpContext.RequestAborted);

        [HttpGet]
        public async Task<IReadOnlyList<ApiTokenView>> List()
        {
            Response.Headers.CacheControl = "no-store";
            return await tokens.ListAsync(UserId, HttpContext.RequestAborted);
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateTokenRequest request)
        {
            Response.Headers.CacheControl = "no-store";
            ApiTokenCreateResult result = await tokens.CreateAsync(UserId, request?.Name, request?.ExpiresInDays, HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                return BadRequest(new AccountController.ErrorResponse { Errors = result.Errors });
            }

            return Ok(new CreatedToken { Token = result.Token, Value = result.Secret });
        }

        [HttpDelete("{tokenId:guid}")]
        public async Task<IActionResult> Revoke(Guid tokenId) =>
            await tokens.RevokeAsync(UserId, tokenId, byAdministrator: false, HttpContext.RequestAborted) ? NoContent() : NotFound();

        private Guid UserId => AppAuth.GetUserId(User) ?? Guid.Empty;
    }

    /// <summary>
    /// ADR-077: zestawienie tokenów wszystkich kont (bez wartości, tylko wskazówka 3 + 3 znaki) i ustawienia długości
    /// oraz ważności. Wyłącznie administrator w sesji przeglądarki.
    /// </summary>
    [Route("api/admin/api-tokens")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminApiTokenOverviewController : ControllerBase
    {
        private readonly IApiTokenService tokens;

        public AdminApiTokenOverviewController(IApiTokenService tokens)
        {
            this.tokens = tokens;
        }

        [HttpGet]
        public async Task<IReadOnlyList<AdminApiTokenView>> ListAll()
        {
            Response.Headers.CacheControl = "no-store";
            return await tokens.ListAllAsync(HttpContext.RequestAborted);
        }

        [HttpGet("settings")]
        public async Task<ApiTokenSettingsView> GetSettings() => await tokens.GetSettingsAsync(HttpContext.RequestAborted);

        [HttpPut("settings")]
        public async Task<IActionResult> PutSettings([FromBody] ApiTokenSettingsInput input)
        {
            ApiTokenSettingsResult result = await tokens.UpdateSettingsAsync(input, HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.Settings) : BadRequest(new AccountController.ErrorResponse { Errors = result.Errors });
        }
    }

    /// <summary>O2 (ADR-042): administrator widzi i unieważnia tokeny dowolnego konta (bez wydawania w czyimś imieniu).</summary>
    [Route("api/admin/users/{userId:guid}/tokens")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminApiTokensController : ControllerBase
    {
        private readonly IApiTokenService tokens;
        private readonly FakeSmtpDbContext dbContext;

        public AdminApiTokensController(IApiTokenService tokens, FakeSmtpDbContext dbContext)
        {
            this.tokens = tokens;
            this.dbContext = dbContext;
        }

        [HttpGet]
        public async Task<ActionResult<IReadOnlyList<ApiTokenView>>> List(Guid userId)
        {
            Response.Headers.CacheControl = "no-store";
            if (!await dbContext.AppUsers.AnyAsync(u => u.Id == userId, HttpContext.RequestAborted))
            {
                return NotFound();
            }

            return Ok(await tokens.ListAsync(userId, HttpContext.RequestAborted));
        }

        /// <summary>ADR-077: reset, unieważnia wszystkie aktywne tokeny konta (każdy wpis w audycie osobno plus wpis zbiorczy).</summary>
        [HttpDelete]
        public async Task<IActionResult> RevokeAll(Guid userId)
        {
            int? count = await tokens.RevokeAllAsync(userId, HttpContext.RequestAborted);
            return count == null ? NotFound() : Ok(new { revoked = count.Value });
        }

        [HttpDelete("{tokenId:guid}")]
        public async Task<IActionResult> Revoke(Guid userId, Guid tokenId) =>
            await tokens.RevokeAsync(userId, tokenId, byAdministrator: true, HttpContext.RequestAborted) ? NoContent() : NotFound();
    }
}
