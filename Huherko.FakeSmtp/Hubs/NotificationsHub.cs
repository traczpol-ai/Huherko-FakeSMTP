using Microsoft.AspNetCore.SignalR;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using System;
using System.Threading.Tasks;

namespace Huherko.FakeSmtp.Hubs
{
    /// <summary>
    /// Punkt końcowy SignalR <c>/hubs/notifications</c>. Od etapu 6 (ADR-023) hub nie ma żadnych publicznych metod
    /// wywoływalnych przez klienta: zdarzenia wysyła <see cref="INotificationsSender"/> przez <c>IHubContext</c>.
    /// Wcześniej (upstream) metody wysyłające były publiczne, więc każdy zalogowany klient mógł je wywołać
    /// i rozesłać fałszywe zdarzenia innym połączeniom.
    /// </summary>
    public class NotificationsHub : Hub
    {
        /// <summary>Grupa połączeń administratorów: zdarzenia sesji SMTP i log serwera (etap 4, ADR-020).</summary>
        public const string AdministratorsGroup = "administrators";

        private readonly ConnectedUsersRegistry connectedUsers;

        public NotificationsHub(ConnectedUsersRegistry connectedUsers)
        {
            this.connectedUsers = connectedUsers ?? throw new ArgumentNullException(nameof(connectedUsers));
        }

        public override async Task OnConnectedAsync()
        {
            Guid? userId = AppAuth.GetUserId(Context.User);
            if (userId.HasValue)
            {
                // Zdarzenia wiadomości trafiają do konkretnych użytkowników (Clients.Users) według ich zakresu ACL.
                connectedUsers.Add(Context.ConnectionId, userId.Value, Context);
            }

            if (Context.User?.IsInRole(Role.AdministratorName) == true)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, AdministratorsGroup);
            }

            await base.OnConnectedAsync();
        }

        public override Task OnDisconnectedAsync(Exception exception)
        {
            connectedUsers.Remove(Context.ConnectionId);
            return base.OnDisconnectedAsync(exception);
        }
    }
}
