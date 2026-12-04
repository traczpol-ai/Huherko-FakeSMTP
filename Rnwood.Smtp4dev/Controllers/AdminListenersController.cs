using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Rnwood.Smtp4dev.Hubs;
using Rnwood.Smtp4dev.Server.Identity;
using Rnwood.Smtp4dev.Server.Listeners;

namespace Rnwood.Smtp4dev.Controllers
{
    /// <summary>
    /// Listenery SMTP/IMAP/POP3 (etap 11a/11b, ADR-030, ADR-031). Wyłącznie Administrator; zmiany wymagają nagłówka antiforgery (globalny filtr).
    /// Lista zawiera listenery domyślne z ustawień (tylko do odczytu, <c>managedBySettings</c>) i dodatkowe z bazy.
    /// Kody: 400 walidacja (pole w <c>errors</c>), 404 brak, 409 cudza zmiana (<c>expectedVersion</c>), port nie dał się
    /// zbindować (z informacją o rollbacku) albo listener domyślny, 500 błąd zapisu (zmiana w procesie cofnięta).
    /// </summary>
    [Route("api/admin/listeners")]
    [ApiController]
    [Authorize(Policy = AppAuth.AdminOnlyPolicy)]
    public class AdminListenersController : ControllerBase
    {
        private readonly ListenerManager listeners;
        private readonly INotificationsSender notifications;

        public AdminListenersController(ListenerManager listeners, INotificationsSender notifications)
        {
            this.listeners = listeners;
            this.notifications = notifications;
        }

        [HttpGet]
        public async Task<IReadOnlyList<ListenerState>> List()
        {
            NoStore();
            return await listeners.GetStatesAsync();
        }

        [HttpGet("{id:guid}")]
        public async Task<ActionResult<ListenerState>> Get(Guid id)
        {
            NoStore();
            ListenerState state = await listeners.GetStateAsync(id);
            return state == null ? NotFound(Problem404()) : state;
        }

        /// <summary>Walidacja i próbny bind bez żadnej zmiany (<c>id</c> opcjonalnie: edytowany listener).</summary>
        [HttpPost("validate")]
        public async Task<IActionResult> Validate([FromBody] ListenerInput input, [FromQuery] Guid? id = null)
        {
            NoStore();
            var result = await listeners.ValidateAsync(id, input);
            return result.Succeeded ? Ok(result.Listener) : ToError(result);
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] ListenerInput input)
        {
            NoStore();
            var result = await listeners.CreateAsync(input);
            if (!result.Succeeded)
            {
                return ToError(result);
            }

            await notifications.OnServerChanged();
            return Created($"api/admin/listeners/{result.Listener.Id}", result.Listener);
        }

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Update(Guid id, [FromBody] ListenerInput input)
        {
            NoStore();
            var result = await listeners.UpdateAsync(id, input);
            if (!result.Succeeded)
            {
                return ToError(result);
            }

            await notifications.OnServerChanged();
            return Ok(result.Listener);
        }

        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete(Guid id, [FromQuery] int? expectedVersion = null)
        {
            NoStore();
            var result = await listeners.DeleteAsync(id, expectedVersion);
            if (!result.Succeeded)
            {
                return ToError(result);
            }

            await notifications.OnServerChanged();
            return NoContent();
        }

        private IActionResult ToError(ListenerOperationResult result)
        {
            switch (result.Error)
            {
                case ListenerOperationError.Validation:
                    return BadRequest(new ValidationProblemDetails(result.ValidationErrors)
                    {
                        Title = "Invalid listener.",
                        Status = StatusCodes.Status400BadRequest,
                    });
                case ListenerOperationError.NotFound:
                    return NotFound(Problem404());
                default:
                    int status = result.Error == ListenerOperationError.PersistFailed ? StatusCodes.Status500InternalServerError : StatusCodes.Status409Conflict;
                    var problem = new ProblemDetails
                    {
                        Title = result.Error switch
                        {
                            ListenerOperationError.VersionConflict => "The listener was changed by someone else.",
                            ListenerOperationError.StartFailed => "The listener could not be started.",
                            ListenerOperationError.ManagedBySettings => "Default listeners are managed in Settings.",
                            _ => "The listener could not be saved.",
                        },
                        Detail = result.Message,
                        Status = status,
                    };
                    problem.Extensions["code"] = result.Error.ToString();
                    if (result.RolledBack != null)
                    {
                        problem.Extensions["rolledBack"] = result.RolledBack;
                    }

                    if (result.Listener != null)
                    {
                        problem.Extensions["listener"] = result.Listener;
                    }

                    return StatusCode(status, problem);
            }
        }

        private static ProblemDetails Problem404() => new() { Title = "Listener not found.", Status = StatusCodes.Status404NotFound };

        private void NoStore()
        {
            Response.Headers.CacheControl = "no-store";
        }
    }
}
