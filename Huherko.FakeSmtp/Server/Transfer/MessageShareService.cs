using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;

namespace Huherko.FakeSmtp.Server.Transfer
{
    public sealed class MessageShareEntry
    {
        public long GrantId { get; init; }
        public Guid? UserId { get; init; }
        public string UserName { get; init; }
        public long? UserGroupId { get; init; }
        public string GroupName { get; init; }
        public bool IsOwner { get; init; }
        public DateTime GrantedAt { get; init; }
    }

    public sealed class MessageShareList
    {
        public Guid MessageId { get; init; }
        public IReadOnlyList<MessageShareEntry> Shares { get; init; } = Array.Empty<MessageShareEntry>();
    }

    public enum ShareOutcome { Ok, NotFound, Invalid }

    public sealed class ShareResult
    {
        public ShareOutcome Outcome { get; init; }
        public string Error { get; init; }
        public MessageShareList List { get; init; }
    }

    /// <summary>
    /// ADR-089: właściciel wiadomości zaimportowanej (.eml/.msg) decyduje, kto ją widzi: może dodać i cofnąć dostęp
    /// użytkownikom i grupom po imporcie. Właścicielem jest użytkownik z własnym grantem (nadanym przez siebie przy imporcie);
    /// administrator może zarządzać dostępami każdej wiadomości z jawnymi grantami. Wiadomości odebrane po SMTP (dostęp z reguł ACL)
    /// nie są udostępniane: reguły ACL pozostają jedynym źródłem dostępu do poczty z sieci.
    /// </summary>
    public interface IMessageShareService
    {
        Task<ShareResult> ListAsync(AccessPrincipal actor, Guid messageId, CancellationToken cancellationToken = default);

        Task<ShareResult> AddAsync(AccessPrincipal actor, Guid messageId, IReadOnlyCollection<Guid> userIds, IReadOnlyCollection<long> groupIds, CancellationToken cancellationToken = default);

        Task<ShareResult> RevokeAsync(AccessPrincipal actor, Guid messageId, long grantId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc />
    public sealed class MessageShareService : IMessageShareService
    {
        private readonly FakeSmtpDbContext dbContext;
        private readonly IAuditLog audit;
        private readonly INotificationsSender notifications;

        public MessageShareService(FakeSmtpDbContext dbContext, IAuditLog audit = null, INotificationsSender notifications = null)
        {
            this.dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            this.audit = audit ?? NullAuditLog.Instance;
            this.notifications = notifications;
        }

        private static ShareResult NotFound() => new ShareResult { Outcome = ShareOutcome.NotFound, Error = "Message not found" };

        private static ShareResult Invalid(string error) => new ShareResult { Outcome = ShareOutcome.Invalid, Error = error };

        /// <summary>Wiadomość, którą aktor może współdzielić; inaczej <c>null</c> (to samo co brak wiadomości, bez zdradzania istnienia).</summary>
        private async Task<Message> FindManageableAsync(AccessPrincipal actor, Guid messageId, CancellationToken cancellationToken)
        {
            if (actor?.UserId == null)
            {
                return null;
            }

            Guid uid = actor.UserId.Value;
            Message message = await dbContext.Messages.Include(m => m.Mailbox).Include(m => m.AccessGrants)
                .FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken);
            if (message == null || message.AccessGrants.Count == 0)
            {
                return null;
            }

            bool isOwner = message.AccessGrants.Any(g => g.UserId == uid && g.GrantedByUserId == uid);
            return isOwner || actor.IsAdministrator ? message : null;
        }

        public async Task<ShareResult> ListAsync(AccessPrincipal actor, Guid messageId, CancellationToken cancellationToken = default)
        {
            Message message = await FindManageableAsync(actor, messageId, cancellationToken);
            return message == null ? NotFound() : new ShareResult { Outcome = ShareOutcome.Ok, List = await BuildListAsync(message.Id, cancellationToken) };
        }

        public async Task<ShareResult> AddAsync(AccessPrincipal actor, Guid messageId, IReadOnlyCollection<Guid> userIds, IReadOnlyCollection<long> groupIds, CancellationToken cancellationToken = default)
        {
            Message message = await FindManageableAsync(actor, messageId, cancellationToken);
            if (message == null)
            {
                return NotFound();
            }

            var users = (userIds ?? Array.Empty<Guid>()).Distinct().ToList();
            var groups = (groupIds ?? Array.Empty<long>()).Distinct().ToList();
            if (users.Count == 0 && groups.Count == 0)
            {
                return Invalid("Select at least one user or group.");
            }

            if (users.Count > MessageImportService.MaxGrantedUsers || groups.Count > MessageImportService.MaxGrantedGroups)
            {
                return Invalid($"At most {MessageImportService.MaxGrantedUsers} users and {MessageImportService.MaxGrantedGroups} groups can be selected.");
            }

            if (users.Count > 0 && await dbContext.AppUsers.CountAsync(u => users.Contains(u.Id) && u.IsEnabled, cancellationToken) != users.Count)
            {
                return Invalid("One or more selected users do not exist or are disabled.");
            }

            if (groups.Count > 0 && await dbContext.UserGroups.CountAsync(g => groups.Contains(g.Id) && g.IsEnabled, cancellationToken) != groups.Count)
            {
                return Invalid("One or more selected groups do not exist or are disabled.");
            }

            int added = 0;
            foreach (Guid userId in users.Where(id => message.AccessGrants.All(g => g.UserId != id)))
            {
                message.AccessGrants.Add(new MessageAccessGrant { UserId = userId, GrantedByUserId = actor.UserId });
                added++;
            }

            foreach (long groupId in groups.Where(id => message.AccessGrants.All(g => g.UserGroupId != id)))
            {
                message.AccessGrants.Add(new MessageAccessGrant { UserGroupId = groupId, GrantedByUserId = actor.UserId });
                added++;
            }

            if (added > 0)
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                await audit.RecordAsync(new AuditEntry(AuditActions.MessageShared)
                    .Target(AuditTargets.Message, message.Id, message.Subject)
                    .With("users", users.Count).With("groups", groups.Count).With("added", added), cancellationToken);
                await NotifyAsync(message);
            }

            return new ShareResult { Outcome = ShareOutcome.Ok, List = await BuildListAsync(message.Id, cancellationToken) };
        }

        public async Task<ShareResult> RevokeAsync(AccessPrincipal actor, Guid messageId, long grantId, CancellationToken cancellationToken = default)
        {
            Message message = await FindManageableAsync(actor, messageId, cancellationToken);
            MessageAccessGrant grant = message?.AccessGrants.FirstOrDefault(g => g.Id == grantId);
            if (grant == null)
            {
                return NotFound();
            }

            if (grant.UserId != null && grant.GrantedByUserId == grant.UserId)
            {
                return Invalid("The owner's own access cannot be revoked.");
            }

            dbContext.MessageAccessGrants.Remove(grant);
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.MessageShareRevoked)
                .Target(AuditTargets.Message, message.Id, message.Subject)
                .With("kind", grant.UserId != null ? "user" : "group"), cancellationToken);
            await NotifyAsync(message);
            return new ShareResult { Outcome = ShareOutcome.Ok, List = await BuildListAsync(message.Id, cancellationToken) };
        }

        private async Task NotifyAsync(Message message)
        {
            if (notifications == null)
            {
                return;
            }

            try
            {
                await notifications.NotifyMessagesChangedAsync(dbContext, message.Mailbox?.Name, new[] { message.Id });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Powiadomienie jest dodatkiem; lista odświeży się przy następnym pobraniu.
            }
        }

        private async Task<MessageShareList> BuildListAsync(Guid messageId, CancellationToken cancellationToken)
        {
            var shares = await dbContext.MessageAccessGrants.AsNoTracking().Where(g => g.MessageId == messageId)
                .OrderBy(g => g.Id)
                .Select(g => new MessageShareEntry
                {
                    GrantId = g.Id,
                    UserId = g.UserId,
                    UserName = g.User.UserName,
                    UserGroupId = g.UserGroupId,
                    GroupName = g.UserGroup.Name,
                    IsOwner = g.UserId != null && g.GrantedByUserId == g.UserId,
                    GrantedAt = g.CreatedAt,
                }).ToListAsync(cancellationToken);
            return new MessageShareList { MessageId = messageId, Shares = shares };
        }
    }
}
