using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.DbModel.Projections;

namespace Huherko.FakeSmtp.Tests
{
    internal class TestMessagesRepository : IMessagesRepository
    {
        public TestMessagesRepository(params Message[] messages)
        {
            Messages.AddRange(messages);
        }

        public List<DbModel.Message> Messages { get; } = new List<Message>();

        public Task AddMessage(Message message)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task DeleteAllMessages(string mailboxName)
        {
            Messages.Clear();
            return Task.CompletedTask;
        }

        public FakeSmtpDbContext DbContext => throw new NotImplementedException();

        public Task DeleteMessage(Guid id)
        {
            Messages.RemoveAll(m => m.Id == id);
            return Task.CompletedTask;
        }

        public IQueryable<Message> GetAllMessages(bool unTracked = true)
        {
            return Messages.AsQueryable();
        }

        public IQueryable<Message> GetMessages(string mailboxName, string folderName, bool unTracked = true)
        {
            return Messages.AsQueryable();
        }

        public IQueryable<MessageSummaryProjection> GetMessageSummaries(string mailboxName, string folderName)
        {
            return Messages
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
                    IsUnread = m.IsUnread,
                    HasBareLineFeed = m.HasBareLineFeed
                }).AsQueryable();
        }

        public Task MarkAllMessagesRead(string mailboxName)
        {
            foreach (var msg in Messages)
            {
                msg.IsUnread = false;
            }

            return Task.CompletedTask;
        }

        public Task MarkMessageRead(Guid id)
        {
            Messages.FirstOrDefault(m => m.Id == id).IsUnread = false;
            return Task.CompletedTask;
        }

        public Task<Message> TryGetMessageById(Guid id, bool tracked)
        {
            return Task.FromResult( Messages.SingleOrDefault(m => m.Id == id));
        }
            // Etap 6: testowe repozytorium nie liczy reguł ACL; Administrator widzi wszystko, każdy inny principal nic.
        private IEnumerable<Message> InScope(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            principal?.IsAdministrator == true ? Messages : Enumerable.Empty<Message>();

        public IQueryable<Message> GetMessagesInScope(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal, bool unTracked = true) =>
            InScope(principal).AsQueryable();

        public IQueryable<MessageSummaryProjection> GetMessageSummariesInUserFolder(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal, string mailboxName,
            Huherko.FakeSmtp.DbModel.UserFolder folder, System.Linq.Expressions.Expression<Func<Message, bool>> filter = null) => throw new NotSupportedException();

        public IReadOnlyList<MailboxCountsProjection> GetMessageCountsInScope(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            Array.Empty<MailboxCountsProjection>();

        // Etap 7: filtr wyszukiwania strukturalnego wymaga SQL (AclWorld); to repozytorium go nie obsługuje.
        public IQueryable<MessageSummaryProjection> GetMessageSummariesInScope(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal, string mailboxName, string folderName,
            System.Linq.Expressions.Expression<Func<Message, bool>> filter = null) => filter != null ? throw new NotSupportedException() :
            principal?.IsAdministrator == true ? GetMessageSummaries(mailboxName, folderName) : Enumerable.Empty<MessageSummaryProjection>().AsQueryable();

        public Task<Message> TryGetMessageInScope(Guid id, Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal, bool tracked) =>
            Task.FromResult(InScope(principal).SingleOrDefault(m => m.Id == id));

        public async Task<bool> MarkMessageReadInScope(Guid id, Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal)
        {
            if (!InScope(principal).Any(m => m.Id == id)) return false;
            await MarkMessageRead(id);
            return true;
        }

        public Task MarkAllMessagesReadInScope(string mailbox, Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            principal?.IsAdministrator == true ? MarkAllMessagesRead(mailbox) : Task.CompletedTask;

        public async Task<bool> DeleteMessageInScope(Guid id, Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal)
        {
            if (!InScope(principal).Any(m => m.Id == id)) return false;
            await DeleteMessage(id);
            return true;
        }

        public Task<int> DeleteAllMessagesInScope(string mailbox, Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            Task.FromResult(principal?.IsAdministrator == true ? Messages.RemoveAll(_ => true) : 0);

        public IQueryable<Mailbox> GetMailboxesInScope(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            Enumerable.Empty<Mailbox>().AsQueryable();

        public IQueryable<string> GetFolderNamesInScope(string mailboxName, Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            Enumerable.Empty<string>().AsQueryable();
    }
}
