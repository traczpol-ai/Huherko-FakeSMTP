using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Audit
{
    /// <summary>
    /// Opis usuwanej wiadomości do audytu (etap 14): mailbox, folder, data odbioru, nadawca z koperty i temat
    /// (przycięty). Bez treści, nagłówków i załączników.
    /// </summary>
    public sealed record MessageAuditInfo(string Mailbox, string Folder, DateTime ReceivedDate, string From, string Subject);

    public static class MessageAudit
    {
        /// <summary>Opis wiadomości z zapytania już zawężonego do zakresu wywołującego; null, gdy jej nie ma.</summary>
        public static Task<MessageAuditInfo> DescribeAsync(IQueryable<Message> scopedMessages, Guid id) =>
            scopedMessages.Where(m => m.Id == id)
                .Select(m => new MessageAuditInfo(m.Mailbox.Name, m.MailboxFolder.Name, m.ReceivedDate, m.From, m.Subject))
                .FirstOrDefaultAsync();

        public static AuditEntry Deleted(Guid id, MessageAuditInfo info) =>
            new AuditEntry(AuditActions.MessageDeleted)
                .Target(AuditTargets.Message, id, info?.Subject)
                .With("mailbox", info?.Mailbox)
                .With("folder", info?.Folder)
                .With("receivedDate", info?.ReceivedDate)
                .With("from", info?.From);
    }
}
