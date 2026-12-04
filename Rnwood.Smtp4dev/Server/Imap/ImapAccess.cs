using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Server.Acl;
using Rnwood.Smtp4dev.Server.Identity;
using Rnwood.Smtp4dev.Server.Settings;
using Serilog;

namespace Rnwood.Smtp4dev.Server.Imap
{
    /// <summary>
    /// Tożsamość sesji IMAP ustalona przy LOGIN (etap 8, ADR-025). Uprawnienia i zakres nie są tu trzymane:
    /// <see cref="ImapAccessResolver"/> wylicza je z bazy przy każdym poleceniu.
    /// </summary>
    public sealed class ImapIdentity
    {
        private ImapIdentity(Guid? userId, string userName, string securityStamp, bool isAnonymous)
        {
            UserId = userId;
            UserName = userName;
            SecurityStamp = securityStamp;
            IsAnonymous = isAnonymous;
        }

        public Guid? UserId { get; }

        public string UserName { get; }

        /// <summary>SecurityStamp z chwili logowania. Zmiana hasła, roli albo uprawnień unieważnia sesję IMAP.</summary>
        public string SecurityStamp { get; }

        public bool IsAnonymous { get; }

        public static ImapIdentity ForUser(AppUser user) =>
            new ImapIdentity(user.Id, user.UserName, user.SecurityStamp, false);

        public static ImapIdentity Anonymous(string userName) =>
            new ImapIdentity(null, userName, null, true);
    }

    public enum ImapViewKind
    {
        /// <summary>Brak dostępu: sesja bez logowania albo konto wyłączone/zmienione w trakcie sesji.</summary>
        None,

        /// <summary>Administrator: mailbox i foldery jak w upstream, pełne operacje.</summary>
        Administrator,

        /// <summary>User: jeden wirtualny folder INBOX = wiadomości w zakresie ACL ze wszystkich mailboxów (ADR-008, ADR-009).</summary>
        User,

        /// <summary>Anonimowy IMAP (tylko przy jawnym <see cref="ServerOptions.ImapAllowAnonymous"/>): mailbox jak w upstream, tylko odczyt.</summary>
        Anonymous,
    }

    /// <summary>
    /// Widok wiadomości i uprawnienia sesji IMAP w chwili polecenia. Wszystkie zapytania o wiadomości w IMAP
    /// (SELECT/STATUS/FETCH/SEARCH/STORE) idą przez <see cref="GetMessages"/>; dla User jest to
    /// <see cref="IMessageAccessService.ApplyScope"/>.
    /// </summary>
    public sealed class ImapView
    {
        public static readonly IReadOnlyList<string> UserFolders = new[] { MailboxFolder.INBOX };

        private readonly IMessageAccessService accessService;

        public ImapView(ImapViewKind kind, AccessPrincipal principal, string mailboxName, bool canMarkRead, bool canDelete,
            IMessageAccessService accessService)
        {
            Kind = kind;
            Principal = principal ?? AccessPrincipal.None;
            MailboxName = mailboxName;
            CanMarkRead = canMarkRead;
            CanDelete = canDelete;
            this.accessService = accessService;
        }

        public static ImapView None { get; } = new ImapView(ImapViewKind.None, AccessPrincipal.None, null, false, false, null);

        public ImapViewKind Kind { get; }

        public AccessPrincipal Principal { get; }

        /// <summary>Mailbox sesji dla Administratora i anonimowego (upstream: <c>DefaultMailbox</c> z konfiguracji albo „Default”). Null dla User.</summary>
        public string MailboxName { get; }

        public bool CanMarkRead { get; }

        public bool CanDelete { get; }

        /// <summary>APPEND, COPY/MOVE oraz CREATE/DELETE/RENAME folderów: tylko Administrator (ADR-009).</summary>
        public bool CanModifyMailbox => Kind == ImapViewKind.Administrator;

        public bool IsReadOnly => !CanMarkRead && !CanDelete;

        /// <summary>Nazwy folderów widocznych w LIST/LSUB.</summary>
        public IReadOnlyList<string> GetFolderNames(Smtp4devDbContext dbContext)
        {
            switch (Kind)
            {
                case ImapViewKind.User:
                    return UserFolders;
                case ImapViewKind.Administrator:
                case ImapViewKind.Anonymous:
                    string mailboxName = MailboxName;
                    return dbContext.MailboxFolders.AsNoTracking()
                        .Where(f => f.Mailbox.Name == mailboxName)
                        .Select(f => f.Name)
                        .ToList();
                default:
                    return Array.Empty<string>();
            }
        }

        public bool FolderExists(Smtp4devDbContext dbContext, string folderName)
        {
            switch (Kind)
            {
                case ImapViewKind.User:
                    return folderName == MailboxFolder.INBOX;
                case ImapViewKind.Administrator:
                case ImapViewKind.Anonymous:
                    string mailboxName = MailboxName;
                    return dbContext.MailboxFolders.Any(f => f.Mailbox.Name == mailboxName && f.Name == folderName);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Wiadomości folderu w widoku sesji (bez śledzenia). Folder niewidoczny albo brak dostępu = puste zapytanie,
        /// więc FETCH/SEARCH/STORE po ID spoza widoku nie znajdą wiersza.
        /// </summary>
        public IQueryable<Message> GetMessages(Smtp4devDbContext dbContext, string folderName)
        {
            IQueryable<Message> messages = dbContext.Messages.AsNoTracking();
            switch (Kind)
            {
                case ImapViewKind.User:
                    // Wirtualny INBOX: zakres ACL ze wszystkich mailboxów i folderów; inne foldery nie istnieją.
                    return folderName == MailboxFolder.INBOX
                        ? accessService.ApplyScope(messages, Principal)
                        : messages.Where(m => false);
                case ImapViewKind.Administrator:
                case ImapViewKind.Anonymous:
                    string mailboxName = MailboxName;
                    return messages.Where(m => m.Mailbox != null && m.Mailbox.Name == mailboxName && m.MailboxFolder.Name == folderName);
                default:
                    return messages.Where(m => false);
            }
        }

        /// <summary>
        /// UIDVALIDITY. Administrator i anonimowy: stałe wartości jak w upstream (UID są globalne i nie wracają).
        /// User: skrót identyfikatora i reguł, bo zmiana reguł wprowadza do widoku wiadomości ze starszymi UID,
        /// a klient musi wtedy wyrzucić swój cache (RFC 3501 2.3.1.1).
        /// </summary>
        public int GetUidValidity(string folderName)
        {
            if (Kind != ImapViewKind.User)
            {
                return folderName == MailboxFolder.INBOX ? 1234 : 5678;
            }

            // Kolejność grup i reguł z bazy nie jest gwarantowana, więc postać kanoniczna jest sortowana.
            var canonical = new StringBuilder();
            canonical.Append(Principal.UserId).Append('|');
            foreach (string group in Principal.RootGroups.Select(Canonical).OrderBy(g => g, StringComparer.Ordinal))
            {
                canonical.Append(group);
            }

            // FNV-1a 32 bit: stabilny między procesami (string.GetHashCode nie jest).
            uint hash = 2166136261;
            foreach (byte b in Encoding.UTF8.GetBytes(canonical.ToString()))
            {
                hash = (hash ^ b) * 16777619;
            }

            int value = (int)(hash & 0x7FFFFFFF);
            return value == 0 ? 1 : value;
        }

        private static string Canonical(AccessRuleGroupSnapshot group)
        {
            var sb = new StringBuilder();
            sb.Append('(').Append(group.Operator).Append(':');
            foreach (var rule in group.Rules.OrderBy(r => r.Type).ThenBy(r => r.Value, StringComparer.Ordinal))
            {
                sb.Append(rule.Type).Append('=').Append(rule.Value).Append(';');
            }

            foreach (string child in group.ChildGroups.Select(Canonical).OrderBy(c => c, StringComparer.Ordinal))
            {
                sb.Append(child);
            }

            return sb.Append(')').ToString();
        }
    }

    /// <summary>Wylicza <see cref="ImapView"/> z bazy przy każdym poleceniu IMAP (jak Web, ADR-023: bez cache).</summary>
    public static class ImapAccessResolver
    {
        /// <summary>Mailbox upstream dla loginu: <c>ServerOptions.Users[].DefaultMailbox</c> albo „Default”.</summary>
        public static string GetLegacyMailboxName(string userName, ServerOptions options)
        {
            var configUser = options?.Users?.FirstOrDefault(u => string.Equals(userName, u.Username, StringComparison.OrdinalIgnoreCase));
            return configUser?.DefaultMailbox ?? "Default";
        }

        public static async Task<ImapView> ResolveAsync(Smtp4devDbContext dbContext, IMessageAccessService accessService,
            ImapIdentity identity, ServerOptions options, CancellationToken cancellationToken = default)
        {
            if (identity == null)
            {
                return ImapView.None;
            }

            if (identity.IsAnonymous)
            {
                return options.ImapAllowAnonymous
                    ? new ImapView(ImapViewKind.Anonymous, AccessPrincipal.None, GetLegacyMailboxName(identity.UserName, options), false, false, accessService)
                    : ImapView.None;
            }

            Guid userId = identity.UserId.Value;
            var user = await dbContext.AppUsers.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.UserName, u.IsEnabled, u.SecurityStamp, u.PasswordHash, u.MustChangePassword, u.CanMarkMessagesRead, u.CanDeleteMessages })
                .SingleOrDefaultAsync(cancellationToken);

            if (user == null || !user.IsEnabled || string.IsNullOrEmpty(user.PasswordHash) || user.MustChangePassword
                || !string.Equals(user.SecurityStamp, identity.SecurityStamp, StringComparison.Ordinal))
            {
                return ImapView.None;
            }

            AccessPrincipal principal = await accessService.GetPrincipalAsync(userId, cancellationToken);
            if (principal.UserId == null)
            {
                return ImapView.None;
            }

            if (principal.IsAdministrator)
            {
                return new ImapView(ImapViewKind.Administrator, principal, GetLegacyMailboxName(user.UserName, options), true, true, accessService);
            }

            return new ImapView(ImapViewKind.User, principal, null, user.CanMarkMessagesRead, user.CanDeleteMessages, accessService);
        }
    }

    public enum ImapLoginOutcome
    {
        Succeeded,
        Anonymous,
        Failed,
    }

    /// <summary>
    /// LOGIN IMAP kontami z bazy (etap 8, ADR-025): ten sam hasher i ta sama blokada co logowanie Web
    /// (<see cref="IAccountService"/>). Konto wyłączone albo z wymuszoną zmianą hasła nie loguje się.
    /// Hasła z <c>ServerOptions.Users</c> nie są dla IMAP sprawdzane.
    /// </summary>
    public static class ImapAuthenticator
    {
        private static readonly ILogger log = Log.ForContext(typeof(ImapAuthenticator));

        public static async Task<(ImapLoginOutcome Outcome, ImapIdentity Identity)> LoginAsync(IAccountService accountService,
            Smtp4devDbContext dbContext, string userName, string password, ServerOptions options, CancellationToken cancellationToken = default)
        {
            LoginResult result = await accountService.CheckPasswordSignInAsync(userName, password, "IMAP", cancellationToken);
            if (result.Succeeded)
            {
                if (result.User.MustChangePassword)
                {
                    log.Warning("IMAP login refused for account {UserId}: password change required (sign in to the web UI first)", result.User.Id);
                    return (ImapLoginOutcome.Failed, null);
                }

                return (ImapLoginOutcome.Succeeded, ImapIdentity.ForUser(result.User));
            }

            if (options.ImapAllowAnonymous && result.Outcome == LoginOutcome.InvalidCredentials)
            {
                // Tylko login, który nie jest kontem z bazy: złe hasło do istniejącego konta nie daje widoku anonimowego.
                string normalized = AppUser.NormalizeUserName(userName);
                bool isAccount = !string.IsNullOrEmpty(normalized)
                    && await dbContext.AppUsers.AnyAsync(u => u.NormalizedUserName == normalized, cancellationToken);
                if (!isAccount)
                {
                    log.Information("IMAP anonymous login accepted (ImapAllowAnonymous is enabled)");
                    return (ImapLoginOutcome.Anonymous, ImapIdentity.Anonymous(userName));
                }
            }

            return (ImapLoginOutcome.Failed, null);
        }
    }
}
