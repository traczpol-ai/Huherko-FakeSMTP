using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using NSubstitute;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Rnwood.SmtpServer;

namespace Huherko.FakeSmtp.Tests.TestHelpers
{
    /// <summary>Kolejka wykonująca zadanie od razu (testy repozytorium bez wątku tła).</summary>
    internal sealed class ImmediateTaskQueue : ITaskQueue
    {
        public Task QueueTask(Action action, bool priority)
        {
            action();
            return Task.CompletedTask;
        }

        public void Start()
        {
        }
    }

    /// <summary>Opis wiadomości testowej dla <see cref="AclWorld.AddMessage(TestMessageSpec)"/>.</summary>
    internal sealed class TestMessageSpec
    {
        public string Subject { get; init; } = "subject";
        /// <summary>Odbiorcy z koperty (RCPT TO).</summary>
        public string[] Recipients { get; init; } = Array.Empty<string>();
        /// <summary>Odbiorcy dostarczeni do tej kopii (domyślnie wszyscy z koperty).</summary>
        public string[] DeliveredTo { get; init; }
        /// <summary>Nagłówek To (domyślnie jak koperta).</summary>
        public string[] HeaderTo { get; init; }
        public string[] Cc { get; init; }
        /// <summary>Raw header lines put before the generated ones (ADR-091), for example <c>"Bcc: a@b.example\r\n"</c>.</summary>
        public string ExtraHeaders { get; init; }
        public string HeaderFrom { get; init; } = "sender@sender.example";
        public string EnvelopeFrom { get; init; } = "sender@sender.example";
        public string MessageId { get; init; }
        public string ClientIp { get; init; }
        public string LocalAddress { get; init; }
        public int? LocalPort { get; init; }
        public DateTime? ReceivedDate { get; init; }
        public MessageAclDataGaps ExtraGaps { get; init; }
        public bool WithAttachment { get; init; }
        public bool IsUnread { get; init; } = true;
        public string Mailbox { get; init; } = "Default";
        public string Folder { get; init; } = MailboxFolder.INBOX;
        /// <summary>Własny HTML treści (etap 10c); przy WithAttachment obraz cid:logo i tak jest dołączany.</summary>
        public string HtmlBody { get; init; }
        /// <summary>Dodatkowe załączniki (nazwa, typ MIME, treść) (etap 10c).</summary>
        public (string FileName, string MimeType, byte[] Content)[] Attachments { get; init; }
    }

    /// <summary>
    /// Baza SQLite po migracjach z użytkownikami, regułami ACL, mailboxami i wiadomościami (etap 6). Każde wywołanie
    /// kontrolera dostaje świeży DbContext, jak żądanie HTTP.
    /// </summary>
    internal sealed class AclWorld : IDisposable
    {
        private readonly SqliteInMemory db = new SqliteInMemory();
        private readonly List<IDisposable> contexts = new List<IDisposable>();

        public INotificationsSender Sender { get; set; } = Substitute.For<INotificationsSender>();

        public void Dispose()
        {
            foreach (var c in contexts) c.Dispose();
            db.Dispose();
        }

        public FakeSmtpDbContext NewContext()
        {
            var context = new FakeSmtpDbContext(db.ContextOptions);
            contexts.Add(context);
            return context;
        }

        public AppUser CreateUser(string name, int roleId = Role.UserId, bool enabled = true, params (AccessRuleType Type, string Value)[] rules)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            var user = new AppUser
            {
                UserName = name,
                NormalizedUserName = AppUser.NormalizeUserName(name),
                RoleId = roleId,
                IsEnabled = enabled,
                CanMarkMessagesRead = true,
                CanDeleteMessages = true,
            };
            context.AppUsers.Add(user);
            if (rules.Length > 0)
            {
                var group = new AccessRuleGroup { User = user, Operator = AccessRuleGroupOperator.Or };
                foreach (var (type, value) in rules)
                {
                    group.Rules.Add(new AccessRule { Type = type, Value = value });
                }

                context.AccessRuleGroups.Add(group);
            }

            context.SaveChanges();
            return user;
        }

        public void AddRule(Guid userId, AccessRuleType type, string value)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            var group = new AccessRuleGroup { UserId = userId, Operator = AccessRuleGroupOperator.Or };
            group.Rules.Add(new AccessRule { Type = type, Value = value });
            context.AccessRuleGroups.Add(group);
            context.SaveChanges();
        }

        /// <summary>Opcje bazy dla usług budowanych poza światem (etap 8: serwer IMAP w procesie testu).</summary>
        public DbContextOptions<FakeSmtpDbContext> ContextOptions => db.ContextOptions;

        /// <summary>Zmiana konta wprost w bazie (hasło, uprawnienia, flagi).</summary>
        public void UpdateUser(Guid userId, Action<AppUser> update)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            update(context.AppUsers.Single(u => u.Id == userId));
            context.SaveChanges();
        }

        /// <summary>Ustawia hasło hasherem aplikacji (nowy SecurityStamp).</summary>
        public void SetPassword(Guid userId, string password) =>
            UpdateUser(userId, u => new AppPasswordHasher().SetPassword(u, password));

        public void SetEnabled(Guid userId, bool enabled)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            context.AppUsers.Single(u => u.Id == userId).IsEnabled = enabled;
            context.SaveChanges();
        }

        public Task<Guid> AddMessage(string subject, string[] recipients, string mailboxName = "Default", string folderName = MailboxFolder.INBOX, bool withAttachment = false) =>
            AddMessage(new TestMessageSpec
            {
                Subject = subject,
                Recipients = recipients,
                Mailbox = mailboxName,
                Folder = folderName,
                WithAttachment = withAttachment,
            });

        /// <summary>Wiadomość z pełną kontrolą nad kopertą, nagłówkami i polami połączenia (etap 7).</summary>
        public async Task<Guid> AddMessage(TestMessageSpec spec)
        {
            var mime = new MimeMessage();
            mime.From.Add(MailboxAddress.Parse(spec.HeaderFrom));
            foreach (var r in spec.HeaderTo ?? spec.Recipients) mime.To.Add(MailboxAddress.Parse(r));
            foreach (var c in spec.Cc ?? Array.Empty<string>()) mime.Cc.Add(MailboxAddress.Parse(c));
            mime.Subject = spec.Subject;
            if (spec.MessageId != null) mime.MessageId = spec.MessageId;
            var body = new BodyBuilder { TextBody = "Body of " + spec.Subject };
            if (spec.WithAttachment)
            {
                var image = body.LinkedResources.Add("logo.png", new byte[] { 1, 2, 3, 4 }, new ContentType("image", "png"));
                image.ContentId = "logo";
                body.HtmlBody = spec.HtmlBody ?? $"<html><body>{spec.Subject}<img src=\"cid:logo\"></body></html>";
                body.Attachments.Add("secret.txt", System.Text.Encoding.UTF8.GetBytes("SECRET-" + spec.Subject), new ContentType("text", "plain"));
            }
            else
            {
                body.HtmlBody = spec.HtmlBody ?? $"<html><body>{spec.Subject}</body></html>";
            }

            foreach (var (fileName, mimeType, content) in spec.Attachments ?? Array.Empty<(string, string, byte[])>())
            {
                body.Attachments.Add(fileName, content, ContentType.Parse(mimeType));
            }

            mime.Body = body.ToMessageBody();

            var builder = new MemoryMessageBuilder { From = spec.EnvelopeFrom, ReceivedDate = DateTime.Now };
            foreach (var r in spec.Recipients) builder.Recipients.Add(r);
            await using (Stream data = await builder.WriteData())
            {
                // CRLF jak w prawdziwym SMTP (domyślny format MimeKit na Linuksie to LF, a parser IMAP LumiSoft wymaga CRLF).
                await data.WriteAsync(System.Text.Encoding.UTF8.GetBytes(spec.ExtraHeaders ?? string.Empty));
                mime.WriteTo(new FormatOptions { NewLineFormat = NewLineFormat.Dos }, data);
            }

            DbModel.Message message = await new MessageConverter(new MimeProcessingService()).ConvertAsync(await builder.ToMessage(), spec.DeliveredTo ?? spec.Recipients);

            if (spec.ClientIp != null)
            {
                var ip = System.Net.IPAddress.Parse(spec.ClientIp);
                message.ClientAddress = AclAddressNormalizer.NormalizeIp(ip);
                message.ClientAddressBytes = AclAddressNormalizer.IpToBytes(ip);
                message.AclDataGaps &= ~MessageAclDataGaps.ClientAddress;
            }

            if (spec.LocalPort != null)
            {
                message.LocalPort = spec.LocalPort;
                message.LocalAddress = spec.LocalAddress == null ? null : AclAddressNormalizer.NormalizeIp(System.Net.IPAddress.Parse(spec.LocalAddress));
                message.AclDataGaps &= ~MessageAclDataGaps.LocalEndpoint;
            }

            if (spec.ExtraGaps != MessageAclDataGaps.None)
            {
                message.AclDataGaps |= spec.ExtraGaps;
            }

            if (spec.ReceivedDate != null)
            {
                message.ReceivedDate = spec.ReceivedDate.Value;
            }

            await using var context = new FakeSmtpDbContext(db.ContextOptions);
            var mailbox = await context.Mailboxes.Include(m => m.MailboxFolders).SingleOrDefaultAsync(m => m.Name == spec.Mailbox);
            if (mailbox == null)
            {
                mailbox = new Mailbox { Name = spec.Mailbox };
                context.Mailboxes.Add(mailbox);
            }

            var folder = mailbox.MailboxFolders.SingleOrDefault(f => f.Name == spec.Folder);
            if (folder == null)
            {
                folder = new MailboxFolder { Name = spec.Folder, Mailbox = mailbox };
                mailbox.MailboxFolders.Add(folder);
            }

            if (spec.Folder != MailboxFolder.INBOX && mailbox.MailboxFolders.All(f => f.Name != MailboxFolder.INBOX))
            {
                mailbox.MailboxFolders.Add(new MailboxFolder { Name = MailboxFolder.INBOX, Mailbox = mailbox });
            }

            message.Mailbox = mailbox;
            message.MailboxFolder = folder;
            message.IsUnread = spec.IsUnread;
            message.ImapUid = ImapUidAllocator.AllocateNextUid(context);
            context.Messages.Add(message);
            await context.SaveChangesAsync();
            return message.Id;
        }

        /// <summary>ADR-058: efektywny stan „nieprzeczytana” dla użytkownika (własny stan, a bez niego stan początkowy wiadomości).</summary>
        public bool IsUnreadFor(Guid messageId, AppUser user)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            bool? own = context.UserMessageStates.AsNoTracking()
                .Where(s => s.UserId == user.Id && s.MessageId == messageId).Select(s => s.IsRead).SingleOrDefault();
            return !(own ?? !context.Messages.AsNoTracking().Single(m => m.Id == messageId).IsUnread);
        }

        /// <summary>ADR-060: usługa reguł poczty z własnym DbContextem (jak żądanie HTTP).</summary>
        public Huherko.FakeSmtp.Server.MailRules.UserMailRuleService MailRulesFor()
        {
            var context = NewContext();
            var access = new MessageAccessService(context);
            return new Huherko.FakeSmtp.Server.MailRules.UserMailRuleService(context, access, new Huherko.FakeSmtp.Server.Mail.UserFolderService(context, access));
        }

        /// <summary>ADR-061: usługa importu .eml/.msg z własnym DbContextem (jak żądanie HTTP).</summary>
        public Huherko.FakeSmtp.Server.Transfer.MessageImportService ImportService(HttpContext http = null)
        {
            var context = NewContext();
            var access = new MessageAccessService(context);
            var folders = new Huherko.FakeSmtp.Server.Mail.UserFolderService(context, access);
            return new Huherko.FakeSmtp.Server.Transfer.MessageImportService(context, new MimeProcessingService(), folders,
                AuditLogFor(http ?? new DefaultHttpContext()), null, new Huherko.FakeSmtp.Server.MailRules.UserMailRuleService(context, access, folders));
        }

        /// <summary>ADR-089: kontroler udostępniania zaimportowanych wiadomości w imieniu użytkownika.</summary>
        public MessageSharesController SharesControllerFor(AppUser user)
        {
            var context = NewContext();
            HttpContext http = HttpContextFor(user);
            return new MessageSharesController(new Huherko.FakeSmtp.Server.Transfer.MessageShareService(context, AuditLogFor(http)), new MessageAccessService(context))
            {
                ControllerContext = new ControllerContext { HttpContext = http },
                ProblemDetailsFactory = new Huherko.FakeSmtp.Tests.Relay.ExternalRelayApiTests.TestProblemDetailsFactory(),
            };
        }

        public MessageTransferController TransferControllerFor(AppUser user)
        {
            var context = NewContext();
            HttpContext http = HttpContextFor(user);
            var access = new MessageAccessService(context);
            return new MessageTransferController(ImportService(http), access, new Huherko.FakeSmtp.Server.Transfer.MessageExportService(context, access), AuditLogFor(http),
                new Huherko.FakeSmtp.Server.Export.ExportJobService(context, new Huherko.FakeSmtp.Server.Export.ExportQueue(),
                    new Huherko.FakeSmtp.Server.Export.ExportFileStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fakesmtp-test-exports")), AuditLogFor(http)))
            {
                ControllerContext = new ControllerContext { HttpContext = http },
                ProblemDetailsFactory = new Huherko.FakeSmtp.Tests.Relay.ExternalRelayApiTests.TestProblemDetailsFactory(),
            };
        }

        public async Task<long> CreateUserGroup(string name, bool enabled, params Guid[] members)
        {
            var result = await new Huherko.FakeSmtp.Server.Identity.UserGroupAdministrationService(NewContext())
                .CreateAsync(Guid.Empty, new Huherko.FakeSmtp.Server.Identity.UserGroupCommand { Name = name, IsEnabled = enabled, MemberIds = members });
            return result.Group.Id;
        }

        public UserMessageState StateOf(Guid userId, Guid messageId)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            return context.UserMessageStates.AsNoTracking().SingleOrDefault(s => s.UserId == userId && s.MessageId == messageId);
        }

        public bool IsRemovedFor(Guid userId, Guid messageId)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            return context.UserMessageStates.AsNoTracking().Any(s => s.UserId == userId && s.MessageId == messageId && s.IsRemoved);
        }

        public DbModel.Message Find(Guid id)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            return context.Messages.AsNoTracking().SingleOrDefault(m => m.Id == id);
        }

        public static HttpContext HttpContextFor(AppUser user) =>
            new DefaultHttpContext { User = user == null ? new System.Security.Claims.ClaimsPrincipal() : AppAuth.CreatePrincipal(user) };

        public MessagesController MessagesControllerFor(AppUser user, Huherko.FakeSmtp.Server.Settings.ServerOptions serverOptions = null,
            IFakeSmtpServer server = null, bool userFolders = false)
        {
            var context = NewContext();
            var access = new MessageAccessService(context);
            var repository = new MessagesRepository(new ImmediateTaskQueue(), Sender, context, access);
            HttpContext http = HttpContextFor(user);
            return new MessagesController(repository, server ?? Substitute.For<IFakeSmtpServer>(), new MimeProcessingService(), access,
                serverOptions == null ? null : new TestOptionsMonitor<Huherko.FakeSmtp.Server.Settings.ServerOptions>(serverOptions),
                AuditLogFor(http), userFolders ? new Huherko.FakeSmtp.Server.Mail.UserFolderService(context, access) : null)
            {
                ControllerContext = new ControllerContext { HttpContext = http },
                ProblemDetailsFactory = new Huherko.FakeSmtp.Tests.Relay.ExternalRelayApiTests.TestProblemDetailsFactory(),
            };
        }

        public MailFoldersController MailFoldersControllerFor(AppUser user)
        {
            var context = NewContext();
            return new MailFoldersController(new Huherko.FakeSmtp.Server.Mail.UserFolderService(context, new MessageAccessService(context)))
            {
                ControllerContext = new ControllerContext { HttpContext = HttpContextFor(user) },
            };
        }

        /// <summary>Foldery użytkownika, w których leży wiadomość (ścieżki), jak w widoku tego użytkownika.</summary>
        public async Task<string[]> FoldersOf(Guid messageId, AppUser user)
        {
            var controller = MessagesControllerFor(user, userFolders: true);
            var folders = await MailFoldersControllerFor(user).List();
            var found = new List<string>();
            foreach (var folder in folders)
            {
                var page = await controller.GetSummaries(null, folderName: folder.Path, pageSize: 100);
                if (page.Results.Any(r => r.Id == messageId)) found.Add(folder.Path);
            }

            return found.ToArray();
        }

        /// <summary>ADR-049: skrzynka z folderami INBOX i Sent (jak tworzy je serwer przy starcie), bez wiadomości.</summary>
        public void EnsureMailbox(string name, params string[] extraFolders)
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            var mailbox = context.Mailboxes.Include(m => m.MailboxFolders).SingleOrDefault(m => m.Name == name);
            if (mailbox == null)
            {
                mailbox = new Mailbox { Name = name };
                context.Mailboxes.Add(mailbox);
            }

            foreach (string folder in new[] { MailboxFolder.INBOX, MailboxFolder.SENT }.Concat(extraFolders))
            {
                if (mailbox.MailboxFolders.All(f => f.Name != folder))
                {
                    mailbox.MailboxFolders.Add(new MailboxFolder { Name = folder, Mailbox = mailbox });
                }
            }

            context.SaveChanges();
        }

        /// <summary>Audit log zapisujący do bazy świata, z aktorem i IP z podanego żądania (etap 14).</summary>
        public Huherko.FakeSmtp.Server.Audit.AuditLog AuditLogFor(HttpContext http = null, TimeProvider time = null) =>
            new Huherko.FakeSmtp.Server.Audit.AuditLog(db.ContextOptions,
                http == null ? null : new HttpContextAccessor { HttpContext = http }, time);

        /// <summary>Wszystkie wpisy audytu w kolejności zapisu.</summary>
        public List<AuditEvent> AuditEvents()
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            return context.AuditEvents.AsNoTracking().OrderBy(e => e.Id).ToList();
        }

        /// <summary>Wszystkie wpisy logu odczytów wiadomości (ADR-088) w kolejności zapisu.</summary>
        public List<MessageReadEvent> MessageReadEvents()
        {
            using var context = new FakeSmtpDbContext(db.ContextOptions);
            return context.MessageReadEvents.AsNoTracking().OrderBy(e => e.Id).ToList();
        }

        public MailboxesController MailboxesControllerFor(AppUser user)
        {
            var context = NewContext();
            var access = new MessageAccessService(context);
            var repository = new MessagesRepository(new ImmediateTaskQueue(), Sender, context, access);
            return new MailboxesController(repository, access)
            {
                ControllerContext = new ControllerContext { HttpContext = HttpContextFor(user) },
            };
        }
    }
}
