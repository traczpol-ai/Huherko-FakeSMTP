using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.DbModel.Projections;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Data
{
    public class MessagesRepository : IMessagesRepository
    {
        private readonly ITaskQueue taskQueue;
        private readonly INotificationsSender notificationsSender;
        private readonly FakeSmtpDbContext dbContext;
        private readonly IMessageAccessService accessService;

        public MessagesRepository(ITaskQueue taskQueue, INotificationsSender notificationsSender, FakeSmtpDbContext dbContext, IMessageAccessService accessService)
        {
            this.taskQueue = taskQueue;
            this.notificationsSender = notificationsSender;
            this.dbContext = dbContext;
            this.accessService = accessService;
        }

        public FakeSmtpDbContext DbContext => this.dbContext;

        private IQueryable<Message> Scoped(AccessPrincipal principal) =>
            accessService.ApplyScope(dbContext.Messages, principal);

        /// <summary>
        /// Round 4 (R4-001): physical removal is limited for messages that carry explicit grants (imported and shared messages, ADR-089).
        /// A user such a message was merely shared with (or a group member) can remove it from their own view (trash), but cannot destroy
        /// the owner's copy for everyone. The owner (self-grant) and administrators keep full delete; mail received over SMTP (no grants) is unchanged.
        /// </summary>
        private IQueryable<Message> PhysicallyDeletable(AccessPrincipal principal)
        {
            IQueryable<Message> scoped = Scoped(principal);
            if (principal == null || principal.IsAdministrator || principal.UserId == null)
            {
                return scoped;
            }

            Guid uid = principal.UserId.Value;
            return scoped.Where(m => !m.AccessGrants.Any() || m.AccessGrants.Any(g => g.UserId == uid && g.GrantedByUserId == uid));
        }

        private void Notify(string mailbox, IReadOnlyCollection<Guid> audience) =>
            notificationsSender?.SendMessagesChangedAsync(mailbox, audience).Wait();

        private IReadOnlyCollection<Guid> Audience(IReadOnlyCollection<Guid> messageIds) =>
            notificationsSender?.GetAudienceAsync(dbContext, messageIds).GetAwaiter().GetResult() ?? Array.Empty<Guid>();

        /// <summary>
        /// ADR-058: stan przeczytania jest indywidualny. Dla użytkownika (<see cref="AccessPrincipal.UserId"/>) wynik to jego
        /// <see cref="UserMessageState.IsRead"/>, a bez własnego stanu stan początkowy wiadomości (<see cref="Message.IsUnread"/>,
        /// którego odtąd nikt nie zmienia). Bez użytkownika (TUI, kod wewnętrzny) obowiązuje stan globalny.
        /// </summary>
        private Expression<Func<Message, bool>> UnreadFor(Guid? userId)
        {
            return UserReadState.Unread(dbContext, userId);
        }

        private void SetReadFor(Guid userId, IEnumerable<Guid> messageIds, bool isRead)
        {
            var ids = messageIds.Distinct().ToList();
            var existing = ids.Chunk(IdBatch)
                .SelectMany(batch => dbContext.UserMessageStates.Where(s => s.UserId == userId && batch.Contains(s.MessageId)).ToList())
                .ToDictionary(s => s.MessageId);
            DateTime now = DateTime.UtcNow;
            foreach (Guid id in ids)
            {
                if (existing.TryGetValue(id, out UserMessageState state))
                {
                    state.IsRead = isRead;
                    state.UpdatedAt = now;
                }
                else
                {
                    dbContext.UserMessageStates.Add(new UserMessageState { UserId = userId, MessageId = id, IsRead = isRead, UpdatedAt = now });
                }
            }
        }

        private const int IdBatch = 500;

        private void MarkRead(IQueryable<Message> query, string mailbox, Guid? userId = null)
        {
            // S11-015: only the ids are read. Loading the messages themselves (with their raw content) took as much memory as the mailbox is big.
            Guid[] unread = query.Where(m => m.Mailbox.Name == mailbox).Where(UnreadFor(userId)).Select(m => m.Id).ToArray();
            if (userId != null)
            {
                SetReadFor(userId.Value, unread, true);
                dbContext.SaveChanges();
            }
            else
            {
                foreach (Guid[] batch in unread.Chunk(IdBatch))
                {
                    dbContext.Messages.Where(m => batch.Contains(m.Id)).ExecuteUpdate(u => u.SetProperty(m => m.IsUnread, false));
                }
            }

            Notify(mailbox, Audience(unread));
        }

        public Task MarkAllMessagesRead(string mailbox)
        {
            return taskQueue.QueueTask(() => MarkRead(dbContext.Messages, mailbox), true);
        }

        public Task MarkAllMessagesReadInScope(string mailbox, AccessPrincipal principal)
        {
            return taskQueue.QueueTask(() => MarkRead(Scoped(principal), mailbox, principal?.UserId), true);
        }

        public Task AddMessage(Message message)
        {
            return taskQueue.QueueTask(() =>
            {
                dbContext.Messages.Add(message);
                dbContext.SaveChanges();
                Notify(message.Mailbox.Name, Audience(new[] { message.Id }));
            }, false);
        }

        private bool MarkOneRead(IQueryable<Message> query, Guid id, bool isRead = true, Guid? userId = null)
        {
            var message = query.Include(m => m.Mailbox).FirstOrDefault(m => m.Id == id);
            if (message == null) return false;
            if (userId != null)
            {
                bool currentlyRead = !dbContext.Messages.Where(m => m.Id == id).Where(UnreadFor(userId)).Any();
                if (currentlyRead == isRead) return true;
                SetReadFor(userId.Value, new[] { id }, isRead);
                dbContext.SaveChanges();
                Notify(message.Mailbox.Name, Audience(new[] { message.Id }));
                return true;
            }

            if (message.IsUnread == !isRead) return true;
            message.IsUnread = !isRead;
            dbContext.SaveChanges();
            Notify(message.Mailbox.Name, Audience(new[] { message.Id }));
            return true;
        }

        public Task MarkMessageRead(Guid id)
        {
            return taskQueue.QueueTask(() => MarkOneRead(dbContext.Messages, id), true);
        }

        public async Task<bool> MarkMessageReadInScope(Guid id, AccessPrincipal principal)
        {
            bool found = false;
            await taskQueue.QueueTask(() => found = MarkOneRead(Scoped(principal), id, true, principal?.UserId), true);
            return found;
        }

        public async Task<bool> SetMessageReadInScope(Guid id, AccessPrincipal principal, bool isRead)
        {
            bool found = false;
            await taskQueue.QueueTask(() => found = MarkOneRead(Scoped(principal), id, isRead, principal?.UserId), true);
            return found;
        }

        public IQueryable<Message> GetAllMessages(bool unTracked = true)
        {
            var query = dbContext.Messages;
            return unTracked ? query.AsNoTracking() : query;
        }

        public IQueryable<Message> GetMessagesInScope(AccessPrincipal principal, bool unTracked = true)
        {
            var query = Scoped(principal);
            return unTracked ? query.AsNoTracking() : query;
        }

        public IQueryable<Message> GetMessages(string mailboxName, string folderName, bool unTracked = true)
        {
            var query = dbContext.Messages
                .Where(m => m.Mailbox != null && m.Mailbox.Name == mailboxName && 
                            m.MailboxFolder.Name == folderName);
            return unTracked ? query.AsNoTracking() : query;
        }

        public IQueryable<MessageSummaryProjection> GetMessageSummaries(string mailboxName, string folderName)
        {
            return ToSummaries(dbContext.Messages, mailboxName, folderName);
        }

        /// <summary>
        /// ADR-058: wiadomości jednego folderu użytkownika. Brak własnego umieszczenia = folder domyślny (Elementy wysłane dla
        /// wiadomości z folderu Sent, w pozostałych przypadkach Odebrane), więc istniejące dane działają bez migracji.
        /// </summary>
        public static Expression<Func<Message, bool>> InUserFolder(Guid userId, UserFolder folder)
        {
            Guid uid = userId;
            Guid fid = folder.Id;
            switch (folder.Kind)
            {
                case UserFolderKind.Inbox:
                    return m => m.UserFolderLinks.Any(l => l.UserId == uid && l.FolderId == fid)
                        || (!m.UserFolderLinks.Any(l => l.UserId == uid) && (m.MailboxFolder == null || m.MailboxFolder.Name != MailboxFolder.SENT));
                case UserFolderKind.Sent:
                    return m => m.UserFolderLinks.Any(l => l.UserId == uid && l.FolderId == fid)
                        || (!m.UserFolderLinks.Any(l => l.UserId == uid) && m.MailboxFolder != null && m.MailboxFolder.Name == MailboxFolder.SENT);
                default:
                    return m => m.UserFolderLinks.Any(l => l.UserId == uid && l.FolderId == fid);
            }
        }

        public IQueryable<MessageSummaryProjection> GetMessageSummariesInUserFolder(AccessPrincipal principal, string mailboxName, UserFolder folder, Expression<Func<Message, bool>> filter = null)
        {
            IQueryable<Message> scoped = InMailbox(Scoped(principal), mailboxName).Where(InUserFolder(principal.UserId.Value, folder));
            return ToSummaries(scoped, mailboxName, null, filter, principal.UserId);
        }

        public IQueryable<MessageSummaryProjection> GetMessageSummariesInScope(AccessPrincipal principal, string mailboxName, string folderName, Expression<Func<Message, bool>> filter = null)
        {
            return ToSummaries(Scoped(principal), mailboxName, folderName, filter, principal?.UserId);
        }

        /// <summary>
        /// PERF-001: filters by the mailbox <em>id</em>, resolved with one tiny indexed query, instead of joining Mailboxes by name. With a constant
        /// MailboxId SQLite walks the (MailboxId, ReceivedDate, Id) index in list order and stops after one page; with the name join it scanned
        /// and sorted every message of the mailbox, so the list slowed down linearly as the mailbox grew.
        /// </summary>
        private IQueryable<Message> InMailbox(IQueryable<Message> source, string mailboxName)
        {
            List<Guid?> mailboxIds = dbContext.Mailboxes.AsNoTracking().Where(b => b.Name == mailboxName).Select(b => (Guid?)b.Id).ToList();
            return source.Where(m => mailboxIds.Contains(EF.Property<Guid?>(m, "MailboxId")));
        }

        private IQueryable<MessageSummaryProjection> ToSummaries(IQueryable<Message> source, string mailboxName, string folderName, Expression<Func<Message, bool>> filter = null,
            Guid? userId = null)
        {
            IQueryable<Message> query;
            if (folderName == null)
            {
                query = InMailbox(source, mailboxName);
            }
            else
            {
                // PERF-001: the folder is resolved to its id first (one tiny indexed query). Comparing names through two joins made SQLite start
                // from the mailbox and scan every message of it; with a constant MailboxFolderId the (MailboxFolderId, ReceivedDate, Id) index
                // serves the filter and the ORDER BY, so a page costs O(page) instead of O(messages in the folder). A folder belongs to exactly
                // one mailbox, so the mailbox name check is implied by the folder id.
                // (MailboxId, Name) is unique, so normally exactly one id; a list keeps the result identical if the name is ever ambiguous.
                List<Guid?> folderIds = dbContext.MailboxFolders.AsNoTracking()
                    .Where(f => f.Name == folderName && f.Mailbox.Name == mailboxName)
                    .Select(f => (Guid?)f.Id).ToList();
                query = source.Where(m => folderIds.Contains(m.MailboxFolderId));
            }
            if (filter != null)
            {
                // Etap 7: filtr wyszukiwania strukturalnego po zakresie i folderze (ADR-005, ADR-024).
                query = query.Where(filter);
            }

            bool hasUser = userId != null;
            Guid uid = userId ?? Guid.Empty;
            return query
                .Select(m => new MessageSummaryProjection()
                {
                    Id = m.Id,
                    From = m.From,
                    To = m.To,
                    Subject = m.Subject,
                    ReceivedDate = m.ReceivedDate,
                    AttachmentCount = m.AttachmentCount,
                    DeliveredTo = m.DeliveredTo,
                    IsRelayed = m.Relays.Count > 0,
                    IsUnread = hasUser
                        ? !(dbContext.UserMessageStates.Where(st => st.UserId == uid && st.MessageId == m.Id).Select(st => st.IsRead).FirstOrDefault() ?? !m.IsUnread)
                        : m.IsUnread,
                    HasBareLineFeed = m.HasBareLineFeed,
                    MimeMetadata = m.MimeMetadata,
                    BodyText = m.BodyText,
                    HeaderRecipients = m.HeaderRecipients
                }).AsNoTracking();
        }

        private bool DeleteOne(IQueryable<Message> query, Guid id)
        {
            var message = query.Include(m => m.Mailbox).FirstOrDefault(m => m.Id == id);
            if (message == null)
            {
                return false;
            }

            // Odbiorcy zdarzenia liczeni przed usunięciem: po nim wiersza już nie ma w niczyim zakresie.
            var audience = Audience(new[] { message.Id });
            dbContext.Messages.Remove(message);
            dbContext.SaveChanges();
            Notify(message.Mailbox.Name, audience);
            return true;
        }

        public Task DeleteMessage(Guid id)
        {
            return taskQueue.QueueTask(() => DeleteOne(dbContext.Messages, id), true);
        }

        public async Task<bool> DeleteMessageInScope(Guid id, AccessPrincipal principal)
        {
            bool found = false;
            await taskQueue.QueueTask(() => found = DeleteOne(PhysicallyDeletable(principal), id), true);
            return found;
        }

        private int DeleteAll(IQueryable<Message> query, string mailbox)
        {
            // S11-015: see MarkRead; dependent rows are removed by the database (ON DELETE CASCADE), as in retention.
            Guid[] ids = query.Where(m => m.Mailbox.Name == mailbox).Select(m => m.Id).ToArray();
            var audience = Audience(ids);
            int deleted = 0;
            foreach (Guid[] batch in ids.Chunk(IdBatch))
            {
                deleted += dbContext.Messages.Where(m => batch.Contains(m.Id)).ExecuteDelete();
            }

            Notify(mailbox, audience);
            return deleted;
        }

        public Task DeleteAllMessages(string mailbox)
        {
            return taskQueue.QueueTask(() => DeleteAll(dbContext.Messages, mailbox), true);
        }

        public async Task<int> DeleteAllMessagesInScope(string mailbox, AccessPrincipal principal)
        {
            int deleted = 0;
            await taskQueue.QueueTask(() => { deleted = DeleteAll(PhysicallyDeletable(principal), mailbox); }, true);
            return deleted;
        }

        public Task<Message> TryGetMessageById(Guid id, bool tracked)
        {
            return this.GetAllMessages(!tracked).SingleOrDefaultAsync(m => m.Id == id);
        }

        public Task<Message> TryGetMessageInScope(Guid id, AccessPrincipal principal, bool tracked)
        {
            return GetMessagesInScope(principal, !tracked).SingleOrDefaultAsync(m => m.Id == id);
        }

        public IQueryable<Mailbox> GetMailboxesInScope(AccessPrincipal principal)
        {
            if (principal?.IsAdministrator == true)
            {
                return dbContext.Mailboxes.AsNoTracking();
            }

            var scoped = Scoped(principal);
            return dbContext.Mailboxes.AsNoTracking().Where(mb => scoped.Any(m => m.Mailbox.Id == mb.Id));
        }

        public IReadOnlyList<MailboxCountsProjection> GetMessageCountsInScope(AccessPrincipal principal)
        {
            if (principal?.UserId == null)
            {
                return Array.Empty<MailboxCountsProjection>(); // ADR-005: without an account nothing is in scope
            }

            // PERF-002: the messages in scope are read once, from a covering index, and grouped by everything the counters depend on. Before, every
            // folder of every mailbox was counted with two queries of its own, and each of them walked all messages again.
            // Mailboxes and folders without a message in scope are not visible to a User, so the counters reveal nothing.
            Guid uid = principal.UserId.Value;
            var groups = (from m in Scoped(principal)
                          join s in dbContext.UserMessageStates.Where(s => s.UserId == uid) on m.Id equals s.MessageId into states
                          from state in states.DefaultIfEmpty()
                          select new
                          {
                              MailboxId = EF.Property<Guid?>(m, "MailboxId"),
                              m.MailboxFolderId,
                              Unread = !(state.IsRead ?? !m.IsUnread), // the same rule as UserReadState.Unread
                              Placed = m.UserFolderLinks.Any(l => l.UserId == uid),
                          })
                .GroupBy(x => x)
                .Select(g => new { g.Key.MailboxId, g.Key.MailboxFolderId, g.Key.Unread, g.Key.Placed, Total = g.Count() })
                .ToList();

            var userFolders = LoadUserFolderPaths(principal);
            var placements = userFolders == null
                ? null
                : (from m in Scoped(principal)
                   join l in dbContext.UserMessageFolders.Where(l => l.UserId == uid) on m.Id equals l.MessageId
                   join s in dbContext.UserMessageStates.Where(s => s.UserId == uid) on m.Id equals s.MessageId into states
                   from state in states.DefaultIfEmpty()
                   select new { MailboxId = EF.Property<Guid?>(m, "MailboxId"), l.FolderId, Unread = !(state.IsRead ?? !m.IsUnread) })
                    .GroupBy(x => x)
                    .Select(g => new { g.Key.MailboxId, g.Key.FolderId, g.Key.Unread, Total = g.Count() })
                    .ToList();

            Dictionary<Guid, string> folderNames = dbContext.MailboxFolders.AsNoTracking().Select(f => new { f.Id, f.Name }).ToDictionary(f => f.Id, f => f.Name);
            string FolderName(Guid? id) => id != null && folderNames.TryGetValue(id.Value, out string name) ? name : null;

            var visibleIds = groups.Select(g => g.MailboxId).ToHashSet();
            var mailboxes = dbContext.Mailboxes.AsNoTracking().Select(mb => new { mb.Id, mb.Name }).ToList()
                .Where(mb => principal.IsAdministrator || visibleIds.Contains(mb.Id))
                .OrderBy(mb => mb.Name, StringComparer.Ordinal);

            var result = new List<MailboxCountsProjection>();
            foreach (var mailbox in mailboxes)
            {
                var inMailbox = groups.Where(g => g.MailboxId == mailbox.Id).ToList();
                var counts = new MailboxCountsProjection
                {
                    Name = mailbox.Name,
                    Total = inMailbox.Sum(g => g.Total),
                    Unread = inMailbox.Where(g => g.Unread).Sum(g => g.Total),
                };

                if (userFolders != null)
                {
                    foreach (var (path, folder) in userFolders)
                    {
                        // The same rule as InUserFolder: own placements, and for Inbox and Sent also the messages the user has not placed anywhere.
                        var placed = placements.Where(p => p.MailboxId == mailbox.Id && p.FolderId == folder.Id).ToList();
                        var byDefault = inMailbox.Where(g => !g.Placed && folder.Kind == (FolderName(g.MailboxFolderId) == MailboxFolder.SENT ? UserFolderKind.Sent : UserFolderKind.Inbox)).ToList();
                        counts.Folders.Add(new FolderCountsProjection
                        {
                            Name = path,
                            Total = placed.Sum(p => p.Total) + byDefault.Sum(g => g.Total),
                            Unread = placed.Where(p => p.Unread).Sum(p => p.Total) + byDefault.Where(g => g.Unread).Sum(g => g.Total),
                        });
                    }

                    result.Add(counts);
                    continue;
                }

                foreach (string folder in GetFolderNamesInScope(mailbox.Name, principal).ToList()
                             .OrderBy(f => f == MailboxFolder.INBOX ? 0 : f == MailboxFolder.SENT ? 1 : 2).ThenBy(f => f, StringComparer.Ordinal))
                {
                    var inFolder = inMailbox.Where(g => FolderName(g.MailboxFolderId) == folder).ToList();
                    counts.Folders.Add(new FolderCountsProjection
                    {
                        Name = folder,
                        Total = inFolder.Sum(g => g.Total),
                        Unread = inFolder.Where(g => g.Unread).Sum(g => g.Total),
                    });
                }

                result.Add(counts);
            }

            return result;
        }

        /// <summary>Foldery użytkownika (kolejność jak w drzewie) z pełnymi ścieżkami; <c>null</c>, gdy użytkownik nie ma jeszcze folderów (tryb sprzed ADR-058).</summary>
        private List<(string Path, UserFolder Folder)> LoadUserFolderPaths(AccessPrincipal principal)
        {
            if (principal?.UserId == null)
            {
                return null;
            }

            Guid uid = principal.UserId.Value;
            List<UserFolder> all = dbContext.UserFolders.AsNoTracking().Where(f => f.UserId == uid).ToList();
            if (all.Count == 0)
            {
                return null;
            }

            var result = new List<(string, UserFolder)>();
            void Visit(UserFolder f, string parent)
            {
                string path = parent == null ? f.Name : parent + "/" + f.Name;
                result.Add((path, f));
                foreach (UserFolder child in all.Where(c => c.ParentId == f.Id).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Visit(child, path);
                }
            }

            foreach (UserFolder root in all.Where(f => f.ParentId == null)
                         .OrderBy(f => f.Kind == UserFolderKind.Custom ? 1 : 0).ThenBy(f => f.Kind == UserFolderKind.Custom ? 0 : (int)f.Kind)
                         .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Visit(root, null);
            }

            return result;
        }

        public IQueryable<string> GetFolderNamesInScope(string mailboxName, AccessPrincipal principal)
        {
            if (principal?.IsAdministrator == true)
            {
                return dbContext.MailboxFolders.Where(f => f.Mailbox.Name == mailboxName).Select(f => f.Name);
            }

            var inMailbox = Scoped(principal).Where(m => m.Mailbox.Name == mailboxName);
            return dbContext.MailboxFolders
                .Where(f => f.Mailbox.Name == mailboxName)
                .Where(f => inMailbox.Any(m => m.MailboxFolderId == f.Id)
                            || (f.Name == MailboxFolder.INBOX && inMailbox.Any()))
                .Select(f => f.Name);
        }
    }
}
