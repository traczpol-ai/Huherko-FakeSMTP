using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Zarządzanie użytkownikami aplikacji (etap 4, ADR-020). Wyłącznie dla roli Administrator
    /// (polityka <see cref="AppAuth.AdminOnlyPolicy"/>, egzekwowana na serwerze). Żądania zmieniające
    /// stan wymagają nagłówka antiforgery (globalny <see cref="CookieAntiforgeryFilter"/>).
    /// Hasła są tylko przyjmowane, nigdy zwracane ani logowane.
    /// </summary>
    [Route("api/admin/users")]
    [ApiController]
    // O2 (ADR-042): konta i reguły ACL tylko z sesji przeglądarki; wyciek tokenu API nie pozwala utworzyć trwałego konta ani zmienić zakresów.
    [Authorize(Policy = AppAuth.InteractiveAdminPolicy)]
    public class AdminUsersController : ControllerBase
    {
        private readonly IUserAdministrationService users;
        private readonly IAccountService accountService;

        public AdminUsersController(IUserAdministrationService users, IAccountService accountService)
        {
            this.users = users;
            this.accountService = accountService;
        }

        public class CreateUserRequest
        {
            public string UserName { get; set; }
            public string DisplayName { get; set; }
            public string Role { get; set; }

            /// <summary>Temporary password; the user has to change it at the first sign-in.</summary>
            public string Password { get; set; }
            public string ConfirmPassword { get; set; }
            public bool CanMarkMessagesRead { get; set; }
            public bool CanDeleteMessages { get; set; }
            public bool CanViewAllRecipients { get; set; }

            /// <summary>default mailbox of the account (empty = Default).</summary>
            public string DefaultMailbox { get; set; }

            /// <summary>
            /// "Local" (default) or "Entra": an account without a password, linked with Entra ID by e-mail/UPN
            /// </summary>
            public string AuthMethod { get; set; }

            /// <summary>Entra UPN/e-mail; when empty, the login is used.</summary>
            public string EntraUpn { get; set; }

            /// <summary>Tenant ID (GUID) of a configured Entra ID tenant; empty = the only configured one.</summary>
            public string EntraTenantId { get; set; }
        }

        public class UpdateUserRequest
        {
            public string UserName { get; set; }
            public string DisplayName { get; set; }
            public string Role { get; set; }
            public bool? IsEnabled { get; set; }
            public bool? MustChangePassword { get; set; }
            public bool? CanMarkMessagesRead { get; set; }
            public bool? CanDeleteMessages { get; set; }
            public bool? CanViewAllRecipients { get; set; }

            /// <summary>default mailbox; null = no change, empty = Default.</summary>
            public string DefaultMailbox { get; set; }

            /// <summary>passkey requirement (local accounts with the role User).</summary>
            public bool? PasskeyRequired { get; set; }
        }

        public class ResetPasswordRequest
        {
            public string NewPassword { get; set; }
            public string ConfirmPassword { get; set; }
        }

        [HttpGet]
        public async Task<IReadOnlyList<AdminUserView>> List()
        {
            NoStore();
            return await users.ListAsync(HttpContext.RequestAborted);
        }

        [HttpGet("{id:guid}")]
        public async Task<ActionResult<AdminUserView>> Get(Guid id)
        {
            NoStore();
            AdminUserView user = await users.GetAsync(id, HttpContext.RequestAborted);
            return user == null ? NotFound() : user;
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateUserRequest request)
        {
            NoStore();
            UserAdminResult result = await users.CreateAsync(ActorId, request == null ? null : new CreateUserCommand
            {
                UserName = request.UserName,
                DisplayName = request.DisplayName,
                Role = request.Role,
                Password = request.Password,
                ConfirmPassword = request.ConfirmPassword,
                CanMarkMessagesRead = request.CanMarkMessagesRead,
                CanDeleteMessages = request.CanDeleteMessages,
                CanViewAllRecipients = request.CanViewAllRecipients,
                DefaultMailbox = request.DefaultMailbox,
                AuthMethod = request.AuthMethod,
                EntraUpn = request.EntraUpn,
                EntraTenantId = request.EntraTenantId,
            }, HttpContext.RequestAborted);

            return result.Succeeded
                ? CreatedAtAction(nameof(Get), new { id = result.User.Id }, result.User)
                : ToError(result);
        }

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] UpdateUserRequest request)
        {
            NoStore();
            UserAdminResult result = await users.UpdateAsync(ActorId, id, request == null ? null : new UpdateUserCommand
            {
                UserName = request.UserName,
                DisplayName = request.DisplayName,
                Role = request.Role,
                IsEnabled = request.IsEnabled,
                MustChangePassword = request.MustChangePassword,
                CanMarkMessagesRead = request.CanMarkMessagesRead,
                CanDeleteMessages = request.CanDeleteMessages,
                CanViewAllRecipients = request.CanViewAllRecipients,
                DefaultMailbox = request.DefaultMailbox,
                PasskeyRequired = request.PasskeyRequired,
            }, HttpContext.RequestAborted);

            if (!result.Succeeded)
            {
                return ToError(result);
            }

            await RefreshOwnSessionIfNeeded(id, result);
            return Ok(result.User);
        }

        [HttpPost("{id:guid}/reset-password")]
        public async Task<IActionResult> ResetPassword(Guid id, [FromBody] ResetPasswordRequest request)
        {
            NoStore();
            UserAdminResult result = await users.ResetPasswordAsync(ActorId, id, request?.NewPassword,
                request?.ConfirmPassword, HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.User) : ToError(result);
        }

        /// <summary>
        /// recovery of access: removes all passkeys of the account (the user registers a new one after the password
        /// sign-in).
        /// </summary>
        [HttpDelete("{id:guid}/passkeys")]
        public async Task<IActionResult> ResetPasskeys(Guid id, [FromServices] Server.Identity.IPasskeyService passkeys)
        {
            NoStore();
            if (await users.GetAsync(id, HttpContext.RequestAborted) == null)
            {
                return NotFound(new AccountController.ErrorResponse { Errors = new[] { "The user does not exist." } });
            }

            await passkeys.ResetAsync(ActorId, id, HttpContext.RequestAborted);
            return Ok(await users.GetAsync(id, HttpContext.RequestAborted));
        }

        [HttpPost("{id:guid}/unlock")]
        public async Task<IActionResult> Unlock(Guid id)
        {
            NoStore();
            UserAdminResult result = await users.UnlockAsync(ActorId, id, HttpContext.RequestAborted);
            return result.Succeeded ? Ok(result.User) : ToError(result);
        }

        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete(Guid id)
        {
            NoStore();
            UserAdminResult result = await users.DeleteAsync(ActorId, id, HttpContext.RequestAborted);
            return result.Succeeded ? NoContent() : ToError(result);
        }

        private Guid ActorId => AppAuth.GetUserId(User) ?? Guid.Empty;

        /// <summary>
        /// Administrator zmienił uprawnienia własnego konta (np. nazwę wyświetlaną lub flagi): nowy SecurityStamp
        /// unieważniłby jego cookie, więc wydajemy nowe z aktualnymi claimami.
        /// </summary>
        private async Task RefreshOwnSessionIfNeeded(Guid id, UserAdminResult result)
        {
            if (!result.SessionsRevoked || id != ActorId)
            {
                return;
            }

            AppUser self = await accountService.FindUserForSessionAsync(id, HttpContext.RequestAborted);
            if (self != null)
            {
                ClaimsPrincipal principal = AppAuth.CreatePrincipal(self, AppAuth.GetSessionId(User));
                await HttpContext.SignInAsync(AppAuth.Scheme, principal, new AuthenticationProperties { IsPersistent = false });
            }
        }

        private IActionResult ToError(UserAdminResult result)
        {
            var body = new AccountController.ErrorResponse { Errors = result.Errors };
            return result.Outcome switch
            {
                UserAdminOutcome.NotFound => NotFound(body),
                UserAdminOutcome.DuplicateUserName => Conflict(body),
                UserAdminOutcome.Forbidden => Conflict(body),
                _ => BadRequest(body),
            };
        }

        private void NoStore()
        {
            Response.Headers.CacheControl = "no-store";
        }
    }
}
