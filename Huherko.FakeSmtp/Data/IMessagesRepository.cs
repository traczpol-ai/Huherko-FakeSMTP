using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.DbModel.Projections;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Data
{
    public interface IMessagesRepository
    {
        Task AddMessage(Message message);

        // Metody bez principala: tylko procesy wewnętrzne (odbiór SMTP, IMAP/POP3 do etapów 8–9, retencja).
        // Kontrolery Web/API używają wyłącznie wariantów *InScope (ADR-005, test architektoniczny ControllersUseOnlyScopedAccessTests).
        Task MarkAllMessagesRead(string mailbox);
        Task MarkMessageRead(Guid id);

        IQueryable<Message> GetAllMessages(bool unTracked = true);

        IQueryable<Message> GetMessages(string mailboxName, string folderName, bool unTracked = true);
        IQueryable<MessageSummaryProjection> GetMessageSummaries(string mailboxName, string folderName);

        Task DeleteMessage(Guid id);

        Task DeleteAllMessages(string mailbox);

        Task<Message> TryGetMessageById(Guid id, bool tracked);

        // --- Etap 6 (ADR-023): dostęp w zakresie ACL principala. Zakres jest zawsze pierwszym filtrem zapytania. ---

        /// <summary>Wszystkie wiadomości w zakresie (scope jako pierwszy <c>Where</c>).</summary>
        IQueryable<Message> GetMessagesInScope(AccessPrincipal principal, bool unTracked = true);

        /// <summary>
        /// Kolejność: scope → mailbox/folder → filtr wyszukiwania strukturalnego (etap 7, opcjonalny) →
        /// (wyszukiwanie tekstowe, sortowanie, stronicowanie u wywołującego).
        /// </summary>
        IQueryable<MessageSummaryProjection> GetMessageSummariesInScope(AccessPrincipal principal, string mailboxName, string folderName, Expression<Func<Message, bool>> filter = null);

        /// <summary>ADR-058: wiadomości w zakresie, które leżą w wybranym folderze użytkownika (stan przeczytania tego użytkownika).</summary>
        IQueryable<MessageSummaryProjection> GetMessageSummariesInUserFolder(AccessPrincipal principal, string mailboxName, UserFolder folder, Expression<Func<Message, bool>> filter = null);

        /// <summary>
        /// Liczniki (wszystkie i nieprzeczytane) per mailbox i folder, liczone wyłącznie po zakresie (etap 7, ADR-024).
        /// Zwraca tylko mailboxy i foldery widoczne dla principala (te same co <see cref="GetMailboxesInScope"/> i
        /// <see cref="GetFolderNamesInScope"/>).
        /// </summary>
        IReadOnlyList<MailboxCountsProjection> GetMessageCountsInScope(AccessPrincipal principal);

        /// <summary>Wiadomość po ID w zakresie; brak wiadomości i brak dostępu = <c>null</c>.</summary>
        Task<Message> TryGetMessageInScope(Guid id, AccessPrincipal principal, bool tracked);

        /// <summary><c>false</c>, gdy wiadomości nie ma albo jest poza zakresem (→ 404).</summary>
        Task<bool> MarkMessageReadInScope(Guid id, AccessPrincipal principal);

        /// <summary>Ustawia stan przeczytania jednej wiadomości z zakresu principala; <c>false</c>, gdy jej nie ma albo jest poza zakresem.</summary>
        Task<bool> SetMessageReadInScope(Guid id, AccessPrincipal principal, bool isRead) =>
            isRead ? MarkMessageReadInScope(id, principal) : throw new NotSupportedException();

        /// <summary>Oznacza tylko wiadomości mailboxa z zakresu principala.</summary>
        Task MarkAllMessagesReadInScope(string mailbox, AccessPrincipal principal);

        /// <summary><c>false</c>, gdy wiadomości nie ma albo jest poza zakresem (→ 404).</summary>
        Task<bool> DeleteMessageInScope(Guid id, AccessPrincipal principal);

        /// <summary>Usuwa tylko wiadomości mailboxa z zakresu principala.</summary>
        /// <returns>The number of messages that were deleted.</returns>
        Task<int> DeleteAllMessagesInScope(string mailbox, AccessPrincipal principal);

        /// <summary>Administrator: wszystkie mailboxy; User: tylko te z co najmniej jedną wiadomością w zakresie.</summary>
        IQueryable<Mailbox> GetMailboxesInScope(AccessPrincipal principal);

        /// <summary>
        /// Administrator: wszystkie foldery mailboxa; User: foldery z wiadomościami w zakresie plus INBOX, o ile mailbox
        /// jest dla niego widoczny (inaczej pusta lista, jak dla nieistniejącego mailboxa).
        /// </summary>
        IQueryable<string> GetFolderNamesInScope(string mailboxName, AccessPrincipal principal);

        FakeSmtpDbContext DbContext { get; }
    }
}
