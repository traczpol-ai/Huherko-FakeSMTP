using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Server.MailRules;

namespace Huherko.FakeSmtp.Server.Transfer
{
    public sealed class ImportOptions
    {
        public IReadOnlyCollection<Guid> UserIds { get; init; } = Array.Empty<Guid>();
        public IReadOnlyCollection<long> GroupIds { get; init; } = Array.Empty<long>();

        /// <summary>Skrzynka, do której trafia wiadomość (musi istnieć). Domyślnie <c>Default</c>.</summary>
        public string Mailbox { get; init; } = Settings.MailboxOptions.DEFAULTNAME;

        /// <summary>Folder importującego (ścieżka); puste lub <c>Inbox</c> = Skrzynka odbiorcza.</summary>
        public string Folder { get; init; }
    }

    public sealed class ImportFileResult
    {
        public string FileName { get; init; }
        public bool Success { get; init; }
        public Guid? MessageId { get; init; }
        public string Subject { get; init; }
        public string Format { get; init; }
        public string Error { get; init; }
    }

    public sealed class ImportTargetUser
    {
        public Guid Id { get; init; }
        public string UserName { get; init; }
    }

    public sealed class ImportTargetGroup
    {
        public long Id { get; init; }
        public string Name { get; init; }
    }

    public sealed class ImportTargets
    {
        public IReadOnlyList<ImportTargetUser> Users { get; init; } = Array.Empty<ImportTargetUser>();
        public IReadOnlyList<ImportTargetGroup> Groups { get; init; } = Array.Empty<ImportTargetGroup>();
    }

    /// <summary>
    /// ADR-061: import plików .eml i .msg przez zalogowanego użytkownika. Wiadomość jest dostępna tylko dla importującego,
    /// wskazanych użytkowników i grup oraz administratora (jawne dostępy, bez reguł ACL po odbiorcach).
    /// </summary>
    public interface IMessageImportService
    {
        Task<ImportTargets> GetTargetsAsync(CancellationToken cancellationToken = default);

        Task<ImportFileResult> ImportAsync(AccessPrincipal importer, string fileName, byte[] data, ImportOptions options, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc />
    public sealed class MessageImportService : IMessageImportService
    {
        public const int MaxFileBytes = 25 * 1024 * 1024;
        public const int MaxRecipients = 1000;
        public const int MaxGrantedUsers = 200;
        public const int MaxGrantedGroups = 50;

        private readonly FakeSmtpDbContext dbContext;
        private readonly MimeProcessingService mimeProcessing;
        private readonly IUserFolderService folders;
        private readonly IAuditLog audit;
        private readonly INotificationsSender notifications;
        private readonly IUserMailRuleService mailRules;

        public MessageImportService(FakeSmtpDbContext dbContext, MimeProcessingService mimeProcessing, IUserFolderService folders,
            IAuditLog audit = null, INotificationsSender notifications = null, IUserMailRuleService mailRules = null)
        {
            this.dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            this.mimeProcessing = mimeProcessing ?? throw new ArgumentNullException(nameof(mimeProcessing));
            this.folders = folders ?? throw new ArgumentNullException(nameof(folders));
            this.audit = audit ?? NullAuditLog.Instance;
            this.notifications = notifications;
            this.mailRules = mailRules;
        }

        public async Task<ImportTargets> GetTargetsAsync(CancellationToken cancellationToken = default)
        {
            var users = await dbContext.AppUsers.AsNoTracking().Where(u => u.IsEnabled).OrderBy(u => u.UserName)
                .Select(u => new ImportTargetUser { Id = u.Id, UserName = u.UserName }).ToListAsync(cancellationToken);
            var groups = await dbContext.UserGroups.AsNoTracking().Where(g => g.IsEnabled).OrderBy(g => g.Name)
                .Select(g => new ImportTargetGroup { Id = g.Id, Name = g.Name }).ToListAsync(cancellationToken);
            return new ImportTargets { Users = users, Groups = groups };
        }

        public async Task<ImportFileResult> ImportAsync(AccessPrincipal importer, string fileName, byte[] data, ImportOptions options, CancellationToken cancellationToken = default)
        {
            options ??= new ImportOptions();
            string name = SafeDisplayName(fileName);
            if (importer?.UserId == null)
            {
                return Fail(name, null, "Sign in to import messages.");
            }

            if (data == null || data.Length == 0)
            {
                return Fail(name, null, "The file is empty.");
            }

            if (data.Length > MaxFileBytes)
            {
                return Fail(name, null, $"The file is larger than {MaxFileBytes / (1024 * 1024)} MB.");
            }

            string extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension != ".eml" && extension != ".msg")
            {
                return Fail(name, null, "Only .eml and .msg files can be imported.");
            }

            bool isMsg = MsgConverter.IsMsg(data);
            string format = isMsg ? "msg" : "eml";
            if (extension == ".msg" && !isMsg)
            {
                return Fail(name, format, "The file has a .msg extension but is not an Outlook message.");
            }

            byte[] eml;
            MimeMessage mime;
            try
            {
                if (isMsg)
                {
                    mime = MsgConverter.ToMime(data);
                    using var buffer = new MemoryStream();
                    mime.WriteTo(buffer);
                    eml = buffer.ToArray();
                }
                else
                {
                    eml = data;
                    using var stream = new MemoryStream(data, writable: false);
                    mime = await MimeMessage.LoadAsync(stream, cancellationToken);
                    if (mime.Headers.Count == 0 || (mime.From.Count == 0 && mime.To.Count == 0 && string.IsNullOrEmpty(mime.Subject) && mime.MessageId == null))
                    {
                        return Fail(name, format, "The file does not look like an e-mail message (no headers found).");
                    }
                }
            }
            catch (MsgFormatException ex)
            {
                return Fail(name, format, ex.Message);
            }
            catch (Exception ex) when (ex is FormatException or ParseException or IOException or ArgumentException)
            {
                return Fail(name, format, "The message could not be read: " + ex.Message);
            }

            var recipients = mime.To.Mailboxes.Concat(mime.Cc.Mailboxes).Concat(mime.Bcc.Mailboxes).Select(a => a.Address).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().ToList();
            if (recipients.Count > MaxRecipients)
            {
                return Fail(name, format, $"The message has more than {MaxRecipients} recipients.");
            }

            if (recipients.Count == 0)
            {
                recipients.Add("imported@localhost");
            }

            // ADR-089: wiadomość będzie udostępniana innym osobom, więc ukrytych odbiorców (Bcc, Resent-Bcc) nie zapisujemy w treści:
            // IMAP, POP3, surowe źródło i eksport zwracają treść, a nie kopertę. Adresy zostają w kopercie (widzi je tylko administrator).
            if (mime.Headers.Contains(HeaderId.Bcc) || mime.Headers.Contains(HeaderId.ResentBcc))
            {
                mime.Headers.RemoveAll(HeaderId.Bcc);
                mime.Headers.RemoveAll(HeaderId.ResentBcc);
                using var stripped = new MemoryStream();
                mime.WriteTo(stripped);
                eml = stripped.ToArray();
            }

            Guid importerId = importer.UserId.Value;
            var userIds = (options.UserIds ?? Array.Empty<Guid>()).Where(id => id != importerId).Distinct().ToList();
            var groupIds = (options.GroupIds ?? Array.Empty<long>()).Distinct().ToList();
            if (userIds.Count > MaxGrantedUsers || groupIds.Count > MaxGrantedGroups)
            {
                return Fail(name, format, $"At most {MaxGrantedUsers} users and {MaxGrantedGroups} groups can be selected.");
            }

            if (userIds.Count > 0 && await dbContext.AppUsers.CountAsync(u => userIds.Contains(u.Id) && u.IsEnabled, cancellationToken) != userIds.Count)
            {
                return Fail(name, format, "One or more selected users do not exist or are disabled.");
            }

            if (groupIds.Count > 0 && await dbContext.UserGroups.CountAsync(g => groupIds.Contains(g.Id) && g.IsEnabled, cancellationToken) != groupIds.Count)
            {
                return Fail(name, format, "One or more selected groups do not exist or are disabled.");
            }

            string mailboxName = string.IsNullOrWhiteSpace(options.Mailbox) ? Settings.MailboxOptions.DEFAULTNAME : options.Mailbox;
            Mailbox mailbox = await dbContext.Mailboxes.FirstOrDefaultAsync(m => m.Name == mailboxName, cancellationToken);
            MailboxFolder inbox = mailbox == null ? null
                : await dbContext.MailboxFolders.FirstOrDefaultAsync(f => f.MailboxId == mailbox.Id && f.Name == MailboxFolder.INBOX, cancellationToken);
            if (mailbox == null || inbox == null)
            {
                return Fail(name, format, $"Mailbox '{mailboxName}' does not exist.");
            }

            UserFolder targetFolder = null;
            if (!string.IsNullOrWhiteSpace(options.Folder) && !string.Equals(options.Folder.Trim(), "Inbox", StringComparison.OrdinalIgnoreCase))
            {
                targetFolder = await folders.ResolveAsync(importerId, options.Folder.Trim(), cancellationToken);
                if (targetFolder == null)
                {
                    return Fail(name, format, $"Folder '{options.Folder}' does not exist.");
                }
            }

            var imported = new ImportedMessage(eml) { From = mime.From.Mailboxes.FirstOrDefault()?.Address ?? "imported@localhost" };
            foreach (string recipient in recipients)
            {
                imported.AddRecipient(recipient);
            }

            DbModel.Message message = await new MessageConverter(mimeProcessing).ConvertAsync(imported, recipients.ToArray(), MessageAclDataSource.Restricted);

            // Zachowujemy datę z oryginału (konwerter ustawia czas importu); niewiarygodne daty zostawiamy bez zmian.
            DateTime original = mime.Date.LocalDateTime;
            if (mime.Date != DateTimeOffset.MinValue && original.Year >= 1990 && original <= DateTime.Now.AddDays(1))
            {
                message.ReceivedDate = original;
            }

            message.Mailbox = mailbox;
            message.MailboxFolder = inbox;
            message.IsUnread = true;
            message.ImapUid = ImapUidAllocator.AllocateNextUid(dbContext);

            message.AccessGrants.Add(new MessageAccessGrant { UserId = importerId, GrantedByUserId = importerId });
            foreach (Guid userId in userIds)
            {
                message.AccessGrants.Add(new MessageAccessGrant { UserId = userId, GrantedByUserId = importerId });
            }

            foreach (long groupId in groupIds)
            {
                message.AccessGrants.Add(new MessageAccessGrant { UserGroupId = groupId, GrantedByUserId = importerId });
            }

            dbContext.Messages.Add(message);
            await dbContext.SaveChangesAsync(cancellationToken);

            if (targetFolder != null)
            {
                await folders.MoveAsync(importer, new[] { message.Id }, targetFolder.Id, false, cancellationToken);
            }

            await audit.RecordAsync(new AuditEntry(AuditActions.MessageImported)
                .Target(AuditTargets.Message, message.Id, message.Subject)
                .With("mailbox", mailbox.Name)
                .With("format", format)
                .With("bytes", data.Length)
                .With("users", userIds.Count)
                .With("groups", groupIds.Count)
                .With("file", name), cancellationToken);

            if (mailRules != null)
            {
                try
                {
                    await mailRules.ApplyToNewMessageAsync(message.Id, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Reguły użytkowników nie mogą unieważnić udanego importu.
                }
            }

            if (notifications != null)
            {
                try
                {
                    await notifications.NotifyMessagesChangedAsync(dbContext, mailbox.Name, new[] { message.Id });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Powiadomienie jest dodatkiem; lista odświeży się przy następnym pobraniu.
                }
            }

            return new ImportFileResult { FileName = name, Success = true, MessageId = message.Id, Subject = message.Subject, Format = format };
        }

        private static ImportFileResult Fail(string fileName, string format, string error) =>
            new ImportFileResult { FileName = fileName, Format = format, Error = error };

        /// <summary>Nazwa pliku do wyświetlenia i audytu: bez ścieżki, znaków sterujących i bez przesadnej długości.</summary>
        private static string SafeDisplayName(string fileName)
        {
            string name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'));
            name = new string(name.Where(c => !char.IsControl(c)).ToArray());
            if (name.Length == 0)
            {
                name = "message";
            }

            return name.Length > 150 ? name[^150..] : name;
        }
    }
}
