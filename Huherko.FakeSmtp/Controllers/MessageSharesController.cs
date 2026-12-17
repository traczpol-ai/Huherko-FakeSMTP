using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSwag.Annotations;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Transfer;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-089: właściciel zaimportowanej wiadomości (.eml/.msg) decyduje, kto ma do niej dostęp. Lista, dodanie i cofnięcie dostępu
    /// użytkownikom i grupom. Wiadomość spoza zakresu wywołującego albo taka, którą wywołujący nie może współdzielić, zachowuje się jak nieistniejąca (404).
    /// </summary>
    [Route("api/messages/{id}/shares")]
    [ApiController]
    [Authorize]
    public class MessageSharesController : ControllerBase
    {
        private readonly IMessageShareService shares;
        private readonly IMessageAccessService accessService;

        public MessageSharesController(IMessageShareService shares, IMessageAccessService accessService)
        {
            this.shares = shares;
            this.accessService = accessService;
        }

        public sealed class ShareRequest
        {
            public Guid[] UserIds { get; set; }
            public long[] GroupIds { get; set; }
        }

        /// <summary>Kto ma dostęp do wiadomości (tylko dla właściciela i administratora).</summary>
        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MessageShareList), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist or you cannot manage its access")]
        public async Task<IActionResult> List(Guid id) =>
            Map(await shares.ListAsync(await accessService.GetPrincipalAsync(User, HttpContext.RequestAborted), id, HttpContext.RequestAborted));

        /// <summary>Nadaje dostęp wskazanym użytkownikom i grupom (powtórzenie jest ignorowane).</summary>
        [HttpPost]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MessageShareList), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist or you cannot manage its access")]
        public async Task<IActionResult> Add(Guid id, [FromBody] ShareRequest request) =>
            Map(await shares.AddAsync(await accessService.GetPrincipalAsync(User, HttpContext.RequestAborted), id,
                (IReadOnlyCollection<Guid>)request?.UserIds ?? Array.Empty<Guid>(), (IReadOnlyCollection<long>)request?.GroupIds ?? Array.Empty<long>(), HttpContext.RequestAborted));

        /// <summary>Cofa dostęp (nie można cofnąć własnego dostępu właściciela).</summary>
        [HttpDelete("{grantId}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MessageShareList), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message or the grant does not exist, or you cannot manage its access")]
        public async Task<IActionResult> Revoke(Guid id, long grantId) =>
            Map(await shares.RevokeAsync(await accessService.GetPrincipalAsync(User, HttpContext.RequestAborted), id, grantId, HttpContext.RequestAborted));

        private IActionResult Map(ShareResult result) => result.Outcome switch
        {
            ShareOutcome.Ok => Ok(result.List),
            ShareOutcome.Invalid => BadRequest(new ProblemDetails { Title = result.Error, Status = StatusCodes.Status400BadRequest }),
            _ => NotFound(new ProblemDetails { Title = result.Error, Status = StatusCodes.Status404NotFound }),
        };
    }
}
