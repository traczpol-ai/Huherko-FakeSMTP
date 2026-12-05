using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Hubs
{
    /// <summary>
    /// Wysyłka zdarzeń SignalR (etap 6, ADR-023). Zdarzenia wiadomości i folderów (z nazwą mailboxa) idą wyłącznie do
    /// tych podłączonych użytkowników, których zakres ACL obejmuje choć jedną zmienioną wiadomość (albo, gdy ID nie są
    /// znane, choć jedną wiadomość mailboxa). Zakres liczony jest w SQL przez <see cref="IMessageAccessService"/> przy
    /// każdym zdarzeniu, więc zmiana reguł, roli albo wyłączenie konta działa od następnego zdarzenia.
    /// </summary>
    public interface INotificationsSender
    {
        /// <summary>
        /// Użytkownicy (spośród podłączonych), którzy widzą choć jedną z podanych wiadomości. Przy usuwaniu wołać
        /// PRZED usunięciem wierszy.
        /// </summary>
        Task<IReadOnlyList<Guid>> GetAudienceAsync(FakeSmtpDbContext dbContext, IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken = default);

        /// <summary>Użytkownicy (spośród podłączonych), którzy widzą choć jedną wiadomość w mailboxie.</summary>
        Task<IReadOnlyList<Guid>> GetMailboxAudienceAsync(FakeSmtpDbContext dbContext, string mailboxName, CancellationToken cancellationToken = default);

        /// <summary><c>messageschanged(mailbox)</c> tylko do podanych użytkowników.</summary>
        Task SendMessagesChangedAsync(string mailboxName, IReadOnlyCollection<Guid> userIds);

        /// <summary><c>folderschanged(mailbox)</c> tylko do podanych użytkowników.</summary>
        Task SendFoldersChangedAsync(string mailboxName, IReadOnlyCollection<Guid> userIds);

        /// <summary>Zmiana dotyczy podanych (istniejących) wiadomości: odbiorcy liczeni teraz.</summary>
        Task NotifyMessagesChangedAsync(FakeSmtpDbContext dbContext, string mailboxName, IReadOnlyCollection<Guid> messageIds);

        /// <summary>Zmiana w mailboxie bez listy ID (IMAP): odbiorcy = widzący cokolwiek w mailboxie po zmianie.</summary>
        Task NotifyMailboxMessagesChangedAsync(FakeSmtpDbContext dbContext, string mailboxName);

        Task NotifyFoldersChangedAsync(FakeSmtpDbContext dbContext, string mailboxName);

        /// <summary><c>messageschanged("*")</c> (odśwież wszystko, bez nazwy mailboxa) do wszystkich podłączonych.</summary>
        Task OnAllMessagesChanged();

        /// <summary>Bez danych: klient pobiera ustawienia przez API (filtrowane w <c>ServerController</c>).</summary>
        Task OnServerChanged();

        /// <summary>Bez danych: klient pobiera listę mailboxów przez API (filtrowaną zakresem).</summary>
        Task OnMailboxesChanged();

        /// <summary>
        /// Zakres użytkownika zmienił się (reguły ACL, etap 10a): <c>mailboxeschanged</c> i <c>messageschanged("*")</c>
        /// tylko do jego połączeń, więc otwarte SPA od razu pobiera listy przez API (już w nowym zakresie).
        /// </summary>
        Task OnUserScopeChanged(Guid userId);

        Task OnSessionsChanged();

        Task OnSessionUpdated(Guid sessionId);

        Task OnServerLogReceived(Service.LogEntry logEntry);
    }

    /// <inheritdoc />
    public class NotificationsSender : INotificationsSender
    {
        private readonly IHubContext<NotificationsHub> hubContext;
        private readonly ConnectedUsersRegistry connectedUsers;

        public NotificationsSender(IHubContext<NotificationsHub> hubContext, ConnectedUsersRegistry connectedUsers)
        {
            this.hubContext = hubContext ?? throw new ArgumentNullException(nameof(hubContext));
            this.connectedUsers = connectedUsers ?? throw new ArgumentNullException(nameof(connectedUsers));
        }

        public Task<IReadOnlyList<Guid>> GetAudienceAsync(FakeSmtpDbContext dbContext, IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken = default)
        {
            if (messageIds == null || messageIds.Count == 0)
            {
                return Task.FromResult<IReadOnlyList<Guid>>(Array.Empty<Guid>());
            }

            Guid[] ids = messageIds.Distinct().ToArray();
            return FilterConnectedAsync(dbContext, scoped => scoped.AnyAsync(m => ids.Contains(m.Id), cancellationToken), cancellationToken);
        }

        public Task<IReadOnlyList<Guid>> GetMailboxAudienceAsync(FakeSmtpDbContext dbContext, string mailboxName, CancellationToken cancellationToken = default)
        {
            return FilterConnectedAsync(dbContext, scoped => scoped.AnyAsync(m => m.Mailbox.Name == mailboxName, cancellationToken), cancellationToken);
        }

        private async Task<IReadOnlyList<Guid>> FilterConnectedAsync(FakeSmtpDbContext dbContext,
            Func<IQueryable<DbModel.Message>, Task<bool>> visible, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(dbContext);
            IReadOnlyList<Guid> connected = connectedUsers.GetConnectedUserIds();
            if (connected.Count == 0)
            {
                return Array.Empty<Guid>();
            }

            var accessService = new MessageAccessService(dbContext);
            var result = new List<Guid>();
            foreach (Guid userId in connected)
            {
                AccessPrincipal principal = await accessService.GetPrincipalAsync(userId, cancellationToken);
                if (principal.UserId == null)
                {
                    continue;
                }

                if (principal.IsAdministrator || await visible(accessService.ApplyScope(dbContext.Messages.AsNoTracking(), principal)))
                {
                    result.Add(userId);
                }
            }

            return result;
        }

        public Task SendMessagesChangedAsync(string mailboxName, IReadOnlyCollection<Guid> userIds) =>
            SendToUsers("messageschanged", mailboxName, userIds);

        public Task SendFoldersChangedAsync(string mailboxName, IReadOnlyCollection<Guid> userIds) =>
            SendToUsers("folderschanged", mailboxName, userIds);

        private Task SendToUsers(string method, string mailboxName, IReadOnlyCollection<Guid> userIds)
        {
            if (userIds == null || userIds.Count == 0)
            {
                return Task.CompletedTask;
            }

            // Domyślny IUserIdProvider SignalR = claim NameIdentifier = AppUser.Id (AppAuth.CreatePrincipal).
            return hubContext.Clients.Users(userIds.Distinct().Select(id => id.ToString()).ToArray()).SendAsync(method, mailboxName);
        }

        public async Task NotifyMessagesChangedAsync(FakeSmtpDbContext dbContext, string mailboxName, IReadOnlyCollection<Guid> messageIds)
        {
            await SendMessagesChangedAsync(mailboxName, await GetAudienceAsync(dbContext, messageIds));
        }

        public async Task NotifyMailboxMessagesChangedAsync(FakeSmtpDbContext dbContext, string mailboxName)
        {
            await SendMessagesChangedAsync(mailboxName, await GetMailboxAudienceAsync(dbContext, mailboxName));
        }

        public async Task NotifyFoldersChangedAsync(FakeSmtpDbContext dbContext, string mailboxName)
        {
            await SendFoldersChangedAsync(mailboxName, await GetMailboxAudienceAsync(dbContext, mailboxName));
        }

        public Task OnAllMessagesChanged() => hubContext.Clients.All.SendAsync("messageschanged", "*");

        public Task OnServerChanged() => hubContext.Clients.All.SendAsync("serverchanged");

        public Task OnMailboxesChanged() => hubContext.Clients.All.SendAsync("mailboxeschanged");

        public async Task OnUserScopeChanged(Guid userId)
        {
            IClientProxy client = hubContext.Clients.User(userId.ToString());
            await client.SendAsync("mailboxeschanged");
            await client.SendAsync("messageschanged", "*");
        }

        public Task OnSessionsChanged() =>
            hubContext.Clients.Group(NotificationsHub.AdministratorsGroup).SendAsync("sessionschanged");

        public Task OnSessionUpdated(Guid sessionId) =>
            hubContext.Clients.Group(NotificationsHub.AdministratorsGroup).SendAsync("sessionupdated", sessionId);

        public Task OnServerLogReceived(Service.LogEntry logEntry) =>
            hubContext.Clients.Group(NotificationsHub.AdministratorsGroup).SendAsync("serverlogreceived", logEntry);
    }
}
