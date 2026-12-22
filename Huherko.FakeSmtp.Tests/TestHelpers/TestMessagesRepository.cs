using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.DbModel.Projections;

namespace Huherko.FakeSmtp.Tests.TestHelpers
{
    internal class TestMessagesRepository : IMessagesRepository
    {
        private readonly List<Message> messages = new List<Message>();

        public FakeSmtpDbContext DbContext => null;

        public Task AddMessage(Message message)
        {
            messages.Add(message);
            return Task.CompletedTask;
        }

        public Task DeleteAllMessages(string mailbox)
        {
            messages.Clear();
            return Task.CompletedTask;
        }

        public Task DeleteMessage(Guid id)
        {
            var m = messages.FirstOrDefault(x => x.Id == id);
            if (m != null) messages.Remove(m);
            return Task.CompletedTask;
        }

        public IQueryable<Message> GetAllMessages(bool unTracked = true) => messages.AsQueryable();

        public IQueryable<Message> GetMessages(string mailboxName, string folderName, bool unTracked = true) => messages.AsQueryable();

        public IQueryable<MessageSummaryProjection> GetMessageSummaries(string mailboxName, string folderName) => messages.Select(m => new MessageSummaryProjection { Id = m.Id, Subject = m.Subject }).AsQueryable();

        public Task<Message> TryGetMessageById(Guid id, bool tracked) => Task.FromResult(messages.FirstOrDefault(x => x.Id == id));

        public Task MarkAllMessagesRead(string mailbox)
        {
            foreach (var m in messages) m.IsUnread = false;
            return Task.CompletedTask;
        }

        public Task MarkMessageRead(Guid id)
        {
            var m = messages.FirstOrDefault(x => x.Id == id);
            if (m != null) m.IsUnread = false;
            return Task.CompletedTask;
        }
            // Etap 6: testowe repozytorium nie liczy reguł ACL; Administrator widzi wszystko, każdy inny principal nic.
        private IEnumerable<Message> InScope(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            principal?.IsAdministrator == true ? messages : Enumerable.Empty<Message>();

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
            Task.FromResult(principal?.IsAdministrator == true ? messages.RemoveAll(_ => true) : 0);

        public IQueryable<Mailbox> GetMailboxesInScope(Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            Enumerable.Empty<Mailbox>().AsQueryable();

        public IQueryable<string> GetFolderNamesInScope(string mailboxName, Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal) =>
            Enumerable.Empty<string>().AsQueryable();
    }
}
