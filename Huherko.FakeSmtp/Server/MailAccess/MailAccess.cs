using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Server.Settings;
using Serilog;

namespace Huherko.FakeSmtp.Server.MailAccess
{
    /// <summary>Protokół pocztowy klienta: wybiera kanał logowania (log, blokada) i przełącznik trybu anonimowego.</summary>
    public enum MailProtocol
    {
        Imap,
        Pop3,

        /// <summary>Tylko do logowania tokenem OAuth2 w SMTP AUTH (RA-008); nie ma widoku skrzynki.</summary>
        Smtp,
    }

    /// <summary>
    /// Tożsamość sesji IMAP/POP3 ustalona przy logowaniu (etap 8, ADR-025; POP3 od etapu 9, ADR-026). Uprawnienia i zakres nie są tu trzymane:
    /// <see cref="MailAccessResolver"/> wylicza je z bazy przy każdym poleceniu.
    /// </summary>
    public sealed class MailIdentity
    {
        private MailIdentity(Guid? userId, string userName, string securityStamp, bool isAnonymous)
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

        public static MailIdentity ForUser(AppUser user) =>
            new MailIdentity(user.Id, user.UserName, user.SecurityStamp, false);

        public static MailIdentity Anonymous(string userName) =>
            new MailIdentity(null, userName, null, true);
    }

    public enum MailViewKind
    {
        /// <summary>Brak dostępu: sesja bez logowania albo konto wyłączone/zmienione w trakcie sesji.</summary>
        None,

        /// <summary>Administrator: mailbox i foldery jak w upstream, pełne operacje.</summary>
        Administrator,

        /// <summary>User: jeden wirtualny folder INBOX = wiadomości w zakresie ACL ze wszystkich mailboxów (ADR-008, ADR-009).</summary>
        User,

        /// <summary>Anonimowy IMAP/POP3 (tylko przy jawnym <see cref="ServerOptions.ImapAllowAnonymous"/> albo <see cref="ServerOptions.Pop3AllowAnonymous"/>): mailbox jak w upstream, tylko odczyt.</summary>
        Anonymous,
    }

    /// <summary>
    /// Widok wiadomości i uprawnienia sesji IMAP albo POP3 w chwili polecenia (wspólny dla obu protokołów od etapu 9). Wszystkie zapytania o wiadomości w IMAP
    /// (SELECT/STATUS/FETCH/SEARCH/STORE) idą przez <see cref="GetMessages"/>; dla User jest to
    /// <see cref="IMessageAccessService.ApplyScope"/>.
    /// </summary>
    public sealed class MailView
    {
        public static readonly IReadOnlyList<string> UserFolders = new[] { MailboxFolder.INBOX };

        private readonly IMessageAccessService accessService;

        public MailView(MailViewKind kind, AccessPrincipal principal, string mailboxName, bool canMarkRead, bool canDelete,
            IMessageAccessService accessService)
        {
            Kind = kind;
            Principal = principal ?? AccessPrincipal.None;
            MailboxName = mailboxName;
            CanMarkRead = canMarkRead;
            CanDelete = canDelete;
            this.accessService = accessService;
        }

        public static MailView None { get; } = new MailView(MailViewKind.None, AccessPrincipal.None, null, false, false, null);

        public MailViewKind Kind { get; }

        public AccessPrincipal Principal { get; }

        /// <summary>Mailbox sesji dla Administratora i anonimowego (upstream: <c>DefaultMailbox</c> z konfiguracji albo „Default”). Null dla User.</summary>
        public string MailboxName { get; }

        public bool CanMarkRead { get; }

        public bool CanDelete { get; }

        /// <summary>APPEND, COPY/MOVE oraz CREATE/DELETE/RENAME folderów: tylko Administrator (ADR-009).</summary>
        public bool CanModifyMailbox => Kind == MailViewKind.Administrator;

        /// <summary>
        /// ADR-059: sesja <c>User</c> zawsze może przenosić, kopiować i indywidualnie usuwać wiadomości w swoim widoku, więc nigdy nie jest
        /// tylko do odczytu. Pozostałe widoki: bez uprawnień do oznaczania i usuwania są tylko do odczytu.
        /// </summary>
        public bool IsReadOnly => Kind != MailViewKind.User && !CanMarkRead && !CanDelete;

        /// <summary>Foldery własne użytkownika (ADR-058): LIST/SELECT/CREATE/DELETE/RENAME/COPY działają na jego drzewie.</summary>
        public bool UsesUserFolders => Kind == MailViewKind.User && Principal.UserId != null;

        /// <summary>Nazwy folderów widocznych w LIST/LSUB.</summary>
        public IReadOnlyList<string> GetFolderNames(FakeSmtpDbContext dbContext)
        {
            switch (Kind)
            {
                case MailViewKind.User:
                    return UserFolderResolver.Paths(UserFolderResolver.LoadEnsured(dbContext, Principal.UserId.Value))
                        .Select(p => UserFolderResolver.ImapName(p.Folder, p.Path)).ToList();
                case MailViewKind.Administrator:
                case MailViewKind.Anonymous:
                    string mailboxName = MailboxName;
                    return dbContext.MailboxFolders.AsNoTracking()
                        .Where(f => f.Mailbox.Name == mailboxName)
                        .Select(f => f.Name)
                        .ToList();
                default:
                    return Array.Empty<string>();
            }
        }

        public bool FolderExists(FakeSmtpDbContext dbContext, string folderName)
        {
            switch (Kind)
            {
                case MailViewKind.User:
                    return UserFolderResolver.Resolve(UserFolderResolver.LoadEnsured(dbContext, Principal.UserId.Value), folderName) != null;
                case MailViewKind.Administrator:
                case MailViewKind.Anonymous:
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
        public IQueryable<Message> GetMessages(FakeSmtpDbContext dbContext, string folderName)
        {
            IQueryable<Message> messages = dbContext.Messages.AsNoTracking();
            switch (Kind)
            {
                case MailViewKind.User:
                    // ADR-059: folder z drzewa użytkownika; zakres ACL ze wszystkich mailboxów, a nieistniejący folder = puste zapytanie.
                    UserFolder folder = UserFolderResolver.Resolve(UserFolderResolver.LoadEnsured(dbContext, Principal.UserId.Value), folderName);
                    return folder == null
                        ? messages.Where(m => false)
                        : accessService.ApplyScope(messages, Principal).Where(MessagesRepository.InUserFolder(Principal.UserId.Value, folder));
                case MailViewKind.Administrator:
                case MailViewKind.Anonymous:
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
            if (Kind != MailViewKind.User)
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

            // ADR-091: without this permission the messages come without Bcc headers. The mark is on this side on purpose: after the
            // update, and after the permission is taken away, a client drops the copies that still have the header.
            if (!Principal.CanViewAllRecipients)
            {
                canonical.Append("|without-bcc");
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

    /// <summary>Wylicza <see cref="MailView"/> z bazy przy każdym poleceniu IMAP/POP3 (jak Web, ADR-023: bez cache).</summary>
    public static class MailAccessResolver
    {
        /// <summary>Mailbox upstream dla loginu: <c>ServerOptions.Users[].DefaultMailbox</c> albo „Default”.</summary>
        public static string GetLegacyMailboxName(string userName, ServerOptions options)
        {
            var configUser = options?.Users?.FirstOrDefault(u => string.Equals(userName, u.Username, StringComparison.OrdinalIgnoreCase));
            return configUser?.DefaultMailbox ?? "Default";
        }

        public static Task<MailView> ResolveAsync(FakeSmtpDbContext dbContext, IMessageAccessService accessService,
            MailIdentity identity, ServerOptions options, CancellationToken cancellationToken = default) =>
            ResolveAsync(dbContext, accessService, identity, options, MailProtocol.Imap, cancellationToken);

        public static bool AllowsAnonymous(ServerOptions options, MailProtocol protocol) =>
            protocol == MailProtocol.Pop3 ? options.Pop3AllowAnonymous : options.ImapAllowAnonymous;

        public static async Task<MailView> ResolveAsync(FakeSmtpDbContext dbContext, IMessageAccessService accessService,
            MailIdentity identity, ServerOptions options, MailProtocol protocol, CancellationToken cancellationToken = default)
        {
            if (identity == null)
            {
                return MailView.None;
            }

            if (identity.IsAnonymous)
            {
                return AllowsAnonymous(options, protocol)
                    ? new MailView(MailViewKind.Anonymous, AccessPrincipal.None, GetLegacyMailboxName(identity.UserName, options), false, false, accessService)
                    : MailView.None;
            }

            Guid userId = identity.UserId.Value;
            var user = await dbContext.AppUsers.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.UserName, u.IsEnabled, u.SecurityStamp, u.PasswordHash, u.MustChangePassword, u.CanMarkMessagesRead, u.CanDeleteMessages, u.DefaultMailbox })
                .SingleOrDefaultAsync(cancellationToken);

            if (user == null || !user.IsEnabled || string.IsNullOrEmpty(user.PasswordHash) || user.MustChangePassword
                || !string.Equals(user.SecurityStamp, identity.SecurityStamp, StringComparison.Ordinal))
            {
                return MailView.None;
            }

            AccessPrincipal principal = await accessService.GetPrincipalAsync(userId, cancellationToken);
            if (principal.UserId == null)
            {
                return MailView.None;
            }

            if (principal.IsAdministrator)
            {
                return new MailView(MailViewKind.Administrator, principal, string.IsNullOrWhiteSpace(user.DefaultMailbox) ? GetLegacyMailboxName(user.UserName, options) : user.DefaultMailbox, true, true, accessService);
            }

            GroupGrants grants = await UserGroupPermissions.LoadAsync(dbContext, userId, cancellationToken);
            return new MailView(MailViewKind.User, principal, null, user.CanMarkMessagesRead || grants.CanMarkMessagesRead,
                user.CanDeleteMessages || grants.CanDeleteMessages, accessService);
        }
    }

    public enum MailLoginOutcome
    {
        Succeeded,
        Anonymous,
        Failed,
    }

    /// <summary>
    /// Logowanie IMAP (LOGIN, etap 8, ADR-025) i POP3 (USER/PASS, etap 9, ADR-026) kontami z bazy: ten sam hasher i ta sama blokada co logowanie Web
    /// (<see cref="IAccountService"/>). Konto wyłączone albo z wymuszoną zmianą hasła nie loguje się.
    /// Hasła z <c>ServerOptions.Users</c> nie są dla IMAP ani POP3 sprawdzane.
    /// </summary>
    public static class MailAuthenticator
    {
        private static readonly ILogger log = Log.ForContext(typeof(MailAuthenticator));

        public static async Task<(MailLoginOutcome Outcome, MailIdentity Identity)> LoginAsync(IAccountService accountService,
            FakeSmtpDbContext dbContext, string userName, string password, ServerOptions options, CancellationToken cancellationToken = default) =>
            await LoginAsync(accountService, dbContext, userName, password, options, MailProtocol.Imap, cancellationToken);

        public static async Task<(MailLoginOutcome Outcome, MailIdentity Identity)> LoginAsync(IAccountService accountService,
            FakeSmtpDbContext dbContext, string userName, string password, ServerOptions options, MailProtocol protocol,
            CancellationToken cancellationToken = default) =>
            await LoginAsync(accountService, dbContext, userName, password, options, protocol, null, cancellationToken);

        /// <summary>Jak wyżej, z adresem IP klienta do audit logu (etap 14, ADR-033).</summary>
        public static async Task<(MailLoginOutcome Outcome, MailIdentity Identity)> LoginAsync(IAccountService accountService,
            FakeSmtpDbContext dbContext, string userName, string password, ServerOptions options, MailProtocol protocol,
            string sourceIp, CancellationToken cancellationToken = default)
        {
            string channel = protocol == MailProtocol.Pop3 ? "POP3" : "IMAP";
            LoginResult result = await accountService.CheckPasswordSignInAsync(userName, password, channel, sourceIp, cancellationToken);
            if (result.Succeeded)
            {
                if (result.User.MustChangePassword)
                {
                    log.Warning("{Channel} login refused for account {UserId}: password change required (sign in to the web UI first)", channel, result.User.Id);
                    return (MailLoginOutcome.Failed, null);
                }

                return (MailLoginOutcome.Succeeded, MailIdentity.ForUser(result.User));
            }

            if (MailAccessResolver.AllowsAnonymous(options, protocol) && result.Outcome == LoginOutcome.InvalidCredentials)
            {
                // Tylko login, który nie jest kontem z bazy: złe hasło do istniejącego konta nie daje widoku anonimowego.
                string normalized = AppUser.NormalizeUserName(userName);
                bool isAccount = !string.IsNullOrEmpty(normalized)
                    && await dbContext.AppUsers.AnyAsync(u => u.NormalizedUserName == normalized, cancellationToken);
                if (!isAccount)
                {
                    log.Information("{Channel} anonymous login accepted ({Setting} is enabled)", channel,
                        protocol == MailProtocol.Pop3 ? nameof(ServerOptions.Pop3AllowAnonymous) : nameof(ServerOptions.ImapAllowAnonymous));
                    return (MailLoginOutcome.Anonymous, MailIdentity.Anonymous(userName));
                }
            }

            return (MailLoginOutcome.Failed, null);
        }

        /// <summary>
        /// RA-008: logowanie OAuth2 (XOAUTH2) tokenem API konta zamiast hasła. Token musi być aktywny (nie unieważniony, nie wygasły,
        /// konto włączone i niezablokowane), a jego właściciel musi być tym samym kontem co login z komendy AUTH. Konto z wymuszoną
        /// zmianą hasła nie loguje się. Nie ma ścieżki anonimowej: zły token to zawsze odmowa.
        /// </summary>
        public static async Task<(MailLoginOutcome Outcome, MailIdentity Identity)> LoginWithTokenAsync(IApiTokenService tokens,
            string userName, string accessToken, MailProtocol protocol, CancellationToken cancellationToken = default)
        {
            string channel = protocol == MailProtocol.Pop3 ? "POP3" : protocol == MailProtocol.Smtp ? "SMTP" : "IMAP";
            if (tokens == null || string.IsNullOrEmpty(userName) || string.IsNullOrEmpty(accessToken))
            {
                return (MailLoginOutcome.Failed, null);
            }

            ApiTokenValidation validation = await tokens.ValidateAsync(accessToken, cancellationToken);
            if (!validation.Succeeded
                || !string.Equals(validation.User.NormalizedUserName, AppUser.NormalizeUserName(userName), StringComparison.Ordinal))
            {
                log.Warning("{Channel} OAuth2 login failed: invalid token or token owner differs from the login", channel);
                return (MailLoginOutcome.Failed, null);
            }

            if (validation.User.MustChangePassword)
            {
                log.Warning("{Channel} OAuth2 login refused for account {UserId}: password change required", channel, validation.User.Id);
                return (MailLoginOutcome.Failed, null);
            }

            log.Information("{Channel} OAuth2 login succeeded for account {UserId}", channel, validation.User.Id);
            return (MailLoginOutcome.Succeeded, MailIdentity.ForUser(validation.User));
        }
    }
}
