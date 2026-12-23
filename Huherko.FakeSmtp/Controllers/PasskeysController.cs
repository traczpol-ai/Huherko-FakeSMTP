using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-076: własne passkeys (WebAuthn) konta lokalnego. Tylko sesja przeglądarki (cookie + antiforgery); token API nie
    /// zarządza passkeys. Rejestracja jest dostępna także w sesji ograniczonej (konto wymaga passkey, a nie ma żadnego).
    /// </summary>
    [Route("api/account/passkeys")]
    [ApiController]
    [Authorize(Policy = AppAuth.PasswordChangePolicy)]
    public class PasskeysController : ControllerBase
    {
        private readonly IPasskeyService passkeys;
        private readonly IConfiguration configuration;

        public PasskeysController(IPasskeyService passkeys, IConfiguration configuration)
        {
            this.passkeys = passkeys;
            this.configuration = configuration;
        }

        public class PasskeyList
        {
            /// <summary>Local account without the role Administrator: only such an account can have passkeys.</summary>
            public bool Eligible { get; set; }

            /// <summary>The administrator requires a passkey for this account.</summary>
            public bool Required { get; set; }

            /// <summary>The server accepts only device-bound passkeys (not synchronised ones).</summary>
            public bool DeviceBoundOnly { get; set; }

            public IReadOnlyList<PasskeyView> Passkeys { get; set; }
        }

        public class CompleteRegistrationRequest
        {
            public string Name { get; set; }

            /// <summary>Result of navigator.credentials.create as JSON.</summary>
            public JsonElement Credential { get; set; }
        }

        [HttpGet]
        public async Task<PasskeyList> List([FromServices] IAccountService accounts)
        {
            Response.Headers.CacheControl = "no-store";
            Guid userId = UserId;
            bool eligible = await passkeys.IsEligibleAsync(userId, HttpContext.RequestAborted);
            return new PasskeyList
            {
                Eligible = eligible,
                Required = AppAuth.PasskeyEnrollmentPending(User) || (eligible && await IsRequiredAsync(accounts, userId)),
                DeviceBoundOnly = PasskeyRelyingPartyResolver.Resolve(configuration, Request).RequireDeviceBound,
                Passkeys = eligible ? await passkeys.ListAsync(userId, HttpContext.RequestAborted) : Array.Empty<PasskeyView>(),
            };
        }

        [HttpPost("options")]
        public async Task<IActionResult> Options()
        {
            Response.Headers.CacheControl = "no-store";
            string json = await passkeys.BeginRegistrationAsync(UserId, PasskeyRelyingPartyResolver.Resolve(configuration, Request),
                HttpContext.RequestAborted);
            return json == null
                ? BadRequest(new AccountController.ErrorResponse { Errors = new[] { "Passkeys are available only for local non-administrator accounts." } })
                : Content(json, "application/json");
        }

        [HttpPost]
        public async Task<IActionResult> Register([FromBody] CompleteRegistrationRequest request)
        {
            Response.Headers.CacheControl = "no-store";
            if (request == null || request.Credential.ValueKind != JsonValueKind.Object)
            {
                return BadRequest(new AccountController.ErrorResponse { Errors = new[] { "Missing passkey response." } });
            }

            PasskeyResult result = await passkeys.CompleteRegistrationAsync(UserId, PasskeyRelyingPartyResolver.Resolve(configuration, Request),
                request.Name, request.Credential.GetRawText(), HttpContext.RequestAborted);
            return result.Succeeded
                ? Ok(result.Passkey)
                : BadRequest(new AccountController.ErrorResponse { Errors = new[] { result.Error } });
        }

        [HttpDelete("{id:guid}")]
        [Authorize(Policy = AppAuth.InteractiveUserPolicy)]
        public async Task<IActionResult> Remove(Guid id)
        {
            PasskeyResult result = await passkeys.RemoveAsync(UserId, id, HttpContext.RequestAborted);
            return result.Outcome switch
            {
                PasskeyOutcome.Succeeded => NoContent(),
                PasskeyOutcome.NotFound => NotFound(new AccountController.ErrorResponse { Errors = new[] { result.Error } }),
                _ => Conflict(new AccountController.ErrorResponse { Errors = new[] { result.Error } }),
            };
        }

        private Guid UserId => AppAuth.GetUserId(User) ?? Guid.Empty;

        private async Task<bool> IsRequiredAsync(IAccountService accounts, Guid userId)
        {
            Huherko.FakeSmtp.DbModel.AppUser user = await accounts.FindUserForSessionAsync(userId, HttpContext.RequestAborted);
            return user != null && user.PasskeyEnforced;
        }
    }
}
