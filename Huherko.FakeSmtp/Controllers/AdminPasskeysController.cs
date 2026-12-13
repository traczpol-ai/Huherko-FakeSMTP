using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>ADR-078: globalne wymaganie passkey dla kont lokalnych. Wyłącznie administrator w sesji przeglądarki.</summary>
    [Route("api/admin/passkeys")]
    [ApiController]
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminPasskeysController : ControllerBase
    {
        private readonly IPasskeyService passkeys;
        private readonly IConfiguration configuration;

        public AdminPasskeysController(IPasskeyService passkeys, IConfiguration configuration)
        {
            this.passkeys = passkeys;
            this.configuration = configuration;
        }

        public class PasskeySettingsInput
        {
            public bool RequireForAllLocalUsers { get; set; }
        }

        [HttpGet("settings")]
        public async Task<PasskeySettingsView> GetSettings()
        {
            Response.Headers.CacheControl = "no-store";
            return await passkeys.GetSettingsAsync(PasskeyRelyingPartyResolver.DeviceBoundOnly(configuration), HttpContext.RequestAborted);
        }

        [HttpPut("settings")]
        public async Task<PasskeySettingsView> PutSettings([FromBody] PasskeySettingsInput input)
        {
            Response.Headers.CacheControl = "no-store";
            return await passkeys.UpdateSettingsAsync(AppAuth.GetUserId(User) ?? Guid.Empty, input?.RequireForAllLocalUsers ?? false,
                PasskeyRelyingPartyResolver.DeviceBoundOnly(configuration), HttpContext.RequestAborted);
        }
    }
}
