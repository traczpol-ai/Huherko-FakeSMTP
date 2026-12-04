using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.SignalR;
using Rnwood.Smtp4dev.DbModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Rnwood.Smtp4dev.Hubs
{
    public class NotificationsHub : Hub
    {
        /// <summary>Grupa połączeń administratorów: zdarzenia sesji SMTP i log serwera (etap 4, ADR-020).</summary>
        public const string AdministratorsGroup = "administrators";

        public override async Task OnConnectedAsync()
        {
            // Hub jest singletonem (upstream), a SignalR ustawia Context/Groups per wywołanie, więc kopiujemy je od razu.
            var context = Context;
            var groups = Groups;
            if (context.User?.IsInRole(Role.AdministratorName) == true)
            {
                await groups.AddToGroupAsync(context.ConnectionId, AdministratorsGroup);
            }

            var heartbeat = context.Features.Get<IConnectionHeartbeatFeature>();
            
           

            heartbeat.OnHeartbeat(a =>
            {

            }, null);

            await base.OnConnectedAsync();
        }

        

        public async Task OnMessagesChanged(string mailbox)
        {
            if (Clients != null)
            {
                await Clients.All.SendAsync("messageschanged", mailbox);
            }
        }

        public async Task OnFoldersChanged(string mailbox)
        {
            if (Clients != null)
            {
                await Clients.All.SendAsync("folderschanged", mailbox);
            }
        }

        public async Task onServerChanged()
        {
            if (Clients != null)
            {
                await Clients.All.SendAsync("serverchanged");
            }
        }

        public async Task OnSessionsChanged()
        {
            if (Clients != null)
            {
                await Clients.Group(AdministratorsGroup).SendAsync("sessionschanged");
            }
        }

        public async Task OnSessionUpdated(Guid sessionId)
        {
            if (Clients != null)
            {
                await Clients.Group(AdministratorsGroup).SendAsync("sessionupdated", sessionId);
            }
        }

        public async Task OnMailboxesChanged()
        {
            if (Clients != null)
            {
                await Clients.All.SendAsync("mailboxeschanged");
            }
        }

        public async Task OnServerLogReceived(Service.LogEntry logEntry)
        {
            if (Clients != null)
            {
                await Clients.Group(AdministratorsGroup).SendAsync("serverlogreceived", logEntry);
            }
        }
    }
}
