namespace Huherko.FakeSmtp.Server.Pop3
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using Huherko.FakeSmtp.Data;
    using Huherko.FakeSmtp.DbModel;
    using Huherko.FakeSmtp.Server.Acl;
    using Huherko.FakeSmtp.Server.MailAccess;

    /// <summary>
    /// Pozycja maildropu POP3: wiadomość z widoku sesji w chwili logowania (RFC 1939: numeracja stała przez całą sesję).
    /// </summary>
    internal sealed class Pop3MaildropEntry
    {
        public Pop3MaildropEntry(int number, Guid id, long size)
        {
            Number = number;
            Id = id;
            Size = size;
        }

        public int Number { get; }

        public Guid Id { get; }

        public long Size { get; }

        /// <summary>UIDL jak w upstream: ID wiadomości i rozmiar.</summary>
        public string Uid => Id.ToString("N") + "-" + Size;
    }

    /// <summary>
    /// Zakres DI jednego polecenia POP3 z widokiem wyliczonym z bazy w tej chwili (etap 9, ADR-026): wyłączenie konta,
    /// zmiana hasła, roli, uprawnień albo reguł działa od następnego polecenia, jak w IMAP (ADR-025) i Web.
    /// </summary>
    internal sealed class Pop3Command : IDisposable
    {
        private Pop3Command(IServiceScope scope, MailView view)
        {
            Scope = scope;
            View = view;
        }

        public IServiceScope Scope { get; }

        public IMessagesRepository Repository => Scope.ServiceProvider.GetRequiredService<IMessagesRepository>();

        public FakeSmtpDbContext DbContext => Repository.DbContext;

        public MailView View { get; }

        /// <summary>Audit log (etap 14); atrapa, gdy zakres DI go nie ma (testy).</summary>
        public Huherko.FakeSmtp.Server.Audit.IAuditLog Audit =>
            Scope.ServiceProvider.GetService<Huherko.FakeSmtp.Server.Audit.IAuditLog>() ?? Huherko.FakeSmtp.Server.Audit.NullAuditLog.Instance;

        public static async Task<Pop3Command> OpenAsync(Pop3SessionContext context, MailIdentity identity, CancellationToken cancellationToken)
        {
            if (context.ScopeFactory == null)
            {
                throw new InvalidOperationException("POP3 session has no service scope factory");
            }

            var scope = context.ScopeFactory.CreateScope();
            try
            {
                var repository = scope.ServiceProvider.GetRequiredService<IMessagesRepository>();
                var dbContext = repository.DbContext;
                var access = scope.ServiceProvider.GetService<IMessageAccessService>() ?? new MessageAccessService(dbContext);
                var view = await MailAccessResolver.ResolveAsync(dbContext, access, identity, context.Options, MailProtocol.Pop3, cancellationToken)
                    .ConfigureAwait(false);
                return new Pop3Command(scope, view);
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        /// <summary>Wiadomości maildropu (INBOX widoku): User = zakres ACL ze wszystkich mailboxów, Administrator/anonimowy = mailbox jak w upstream.</summary>
        public IQueryable<Message> Messages => View.GetMessages(DbContext, MailboxFolder.INBOX);

        public void Dispose() => Scope.Dispose();
    }

    /// <summary>Wspólne kroki handlerów POP3 w stanie TRANSACTION (etap 9, ADR-026).</summary>
    internal static class Pop3Transaction
    {
        public const string NoSuchMessage = "-ERR No such message";

        /// <summary>ADR-088: RETR i TOP to odczyt wiadomości; wpis audytu (metadane, bez treści; okno 10 minut na wiadomość i konto).</summary>
        public static Task AuditReadAsync(Pop3SessionContext context, Pop3Command command, Guid id, CancellationToken cancellationToken) =>
            Huherko.FakeSmtp.Server.Audit.MessageReadAudit.RecordAsync(
                command.Scope.ServiceProvider.GetService<IMessageAccessService>() ?? new MessageAccessService(command.DbContext),
                command.Audit, command.View.Principal, new[] { id }, Huherko.FakeSmtp.Server.Audit.MessageReadAudit.Kinds.Fetch,
                cancellationToken: cancellationToken, actorId: context.Identity?.UserId, actorName: context.Identity?.UserName,
                channel: Huherko.FakeSmtp.Server.Audit.AuditChannels.Pop3, sourceIp: context.RemoteAddress);

        /// <summary>
        /// Otwiera polecenie w stanie TRANSACTION. Null = brak logowania (odpowiedź już wysłana). Jeśli konto straciło
        /// dostęp (wyłączone, zmienione hasło/rola/uprawnienia), sesja jest kończona bez usuwania wiadomości.
        /// </summary>
        public static async Task<Pop3Command> BeginAsync(Pop3SessionContext context, CancellationToken cancellationToken)
        {
            if (!context.Authenticated)
            {
                await context.WriteLineAsync("-ERR Not authenticated").ConfigureAwait(false);
                return null;
            }

            var command = await Pop3Command.OpenAsync(context, context.Identity, cancellationToken).ConfigureAwait(false);
            if (command.View.Kind == MailViewKind.None)
            {
                command.Dispose();
                context.Logger?.LogPop3AccessRevoked(context.Identity);
                await context.WriteLineAsync("-ERR [AUTH] Access to this mailbox is no longer allowed, closing session").ConfigureAwait(false);
                throw new OperationCanceledException("POP3 access revoked");
            }

            return command;
        }

        /// <summary>
        /// Pozycje maildropu dostępne teraz: nieoznaczone do usunięcia i nadal w widoku (usunięte gdzie indziej albo poza
        /// zakresem po zmianie reguł znikają, ale pozostałe zachowują numery).
        /// </summary>
        public static IReadOnlyList<Pop3MaildropEntry> Available(Pop3SessionContext context, Pop3Command command)
        {
            var candidates = context.Maildrop.Where(e => !context.MarkedForDeletion.Contains(e.Number)).ToList();
            if (candidates.Count == 0)
            {
                return candidates;
            }

            var ids = candidates.Select(e => e.Id).ToList();
            var visible = command.Messages.Where(m => ids.Contains(m.Id)).Select(m => m.Id).ToHashSet();
            return candidates.Where(e => visible.Contains(e.Id)).ToList();
        }

        /// <summary>Pozycja o numerze z argumentu, dostępna teraz. Null = odpowiedź błędu już wysłana.</summary>
        public static async Task<Pop3MaildropEntry> FindAsync(Pop3SessionContext context, Pop3Command command, string argument)
        {
            if (!int.TryParse(argument?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number))
            {
                await context.WriteLineAsync("-ERR Invalid message number").ConfigureAwait(false);
                return null;
            }

            if (context.MarkedForDeletion.Contains(number))
            {
                await context.WriteLineAsync($"-ERR message {number} already deleted").ConfigureAwait(false);
                return null;
            }

            var entry = number >= 1 && number <= context.Maildrop.Count ? context.Maildrop[number - 1] : null;
            if (entry == null || !command.Messages.Any(m => m.Id == entry.Id))
            {
                await context.WriteLineAsync(NoSuchMessage).ConfigureAwait(false);
                return null;
            }

            return entry;
        }

        /// <summary>Treść wiadomości pobrana przez widok (zakres sprawdzany w tym samym zapytaniu).</summary>
        public static byte[] LoadData(Pop3Command command, Guid id) =>
            Acl.HiddenRecipientHeaders.ForPrincipal(command.Messages.Where(m => m.Id == id).Select(m => m.Data).FirstOrDefault(), command.View.Principal);

        /// <summary>Maildrop sesji w chwili logowania: wiadomości widoku od najstarszej.</summary>
        public static List<Pop3MaildropEntry> Snapshot(Pop3Command command)
        {
            bool allRecipients = command.View.Principal.CanViewAllRecipients; // ADR-091: the size without the Bcc headers
            var rows = command.Messages
                .OrderBy(m => m.ImapUid).ThenBy(m => m.ReceivedDate)
                .Select(m => new { m.Id, Size = m.Data.Length - (allRecipients ? 0 : m.HiddenHeaderLength ?? 0) })
                .ToList();
            return rows.Select((r, i) => new Pop3MaildropEntry(i + 1, r.Id, r.Size)).ToList();
        }
    }

    internal static class Pop3Log
    {
        public static void LogPop3AccessRevoked(this Microsoft.Extensions.Logging.ILogger logger, MailIdentity identity) =>
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger,
                "POP3 session for account {UserId} closed: the account no longer has access (disabled or changed)", identity?.UserId);
    }
}
