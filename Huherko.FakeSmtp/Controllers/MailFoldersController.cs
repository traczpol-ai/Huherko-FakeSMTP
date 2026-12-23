using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NSwag.Annotations;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Mail;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// ADR-058: foldery pocztowe zalogowanego użytkownika (Skrzynka odbiorcza, Wersje robocze, Elementy wysłane, Elementy usunięte,
    /// Wiadomości-śmieci, Archiwum oraz własne z podfolderami). Każdy użytkownik widzi i zmienia tylko własną strukturę.
    /// </summary>
    [Route("api/mail/folders")]
    [ApiController]
    [Authorize]
    public class MailFoldersController : ControllerBase
    {
        private readonly IUserFolderService folders;

        public MailFoldersController(IUserFolderService folders)
        {
            this.folders = folders;
        }

        public sealed class FolderRequest
        {
            public string Name { get; set; }

            /// <summary>
            /// Parent folder (empty = top level). When a folder is changed, moveToRoot moves it to the top level.
            /// </summary>
            public Guid? ParentId { get; set; }

            public bool MoveToRoot { get; set; }
        }

        private Guid CurrentUser() => AppAuth.GetUserId(User) ?? throw new UnauthorizedAccessException();

        [HttpGet]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(IReadOnlyList<UserFolderView>), Description = "")]
        public async Task<IReadOnlyList<UserFolderView>> List() => await folders.ListAsync(CurrentUser(), HttpContext.RequestAborted);

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] FolderRequest request) =>
            ToResult(await folders.CreateAsync(CurrentUser(), request?.ParentId, request?.Name, HttpContext.RequestAborted));

        [HttpPut("{id}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] FolderRequest request) =>
            ToResult(await folders.UpdateAsync(CurrentUser(), id, request?.Name, request?.ParentId, request != null && (request.ParentId != null || request.MoveToRoot), HttpContext.RequestAborted));

        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(Guid id) => ToResult(await folders.DeleteAsync(CurrentUser(), id, HttpContext.RequestAborted));

        private IActionResult ToResult(MailFolderResult result)
        {
            switch (result.Outcome)
            {
                case MailFolderOutcome.Succeeded:
                    return result.Folder != null ? Ok(result.Folder) : Ok();
                case MailFolderOutcome.NotFound:
                    return NotFound(new ProblemDetails { Title = result.Errors[0], Status = 404 });
                case MailFolderOutcome.Conflict:
                    return Conflict(new ProblemDetails { Title = result.Errors[0], Status = 409 });
                default:
                    return BadRequest(new ProblemDetails { Title = result.Errors[0], Status = 400 });
            }
        }
    }
}
