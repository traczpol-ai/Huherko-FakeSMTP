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
using Rnwood.Smtp4dev.Controllers;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Hubs;
using Rnwood.Smtp4dev.Server;
using Rnwood.Smtp4dev.Server.Acl;
using Rnwood.Smtp4dev.Server.Identity;
using Rnwood.Smtp4dev.Tests.DBMigrations.Helpers;
using Rnwood.SmtpServer;

namespace Rnwood.Smtp4dev.Tests.TestHelpers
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

        public Smtp4devDbContext NewContext()
        {
            var context = new Smtp4devDbContext(db.ContextOptions);
            contexts.Add(context);
            return context;
        }

        public AppUser CreateUser(string name, int roleId = Role.UserId, bool enabled = true, params (AccessRuleType Type, string Value)[] rules)
        {
            using var context = new Smtp4devDbContext(db.ContextOptions);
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
            using var context = new Smtp4devDbContext(db.ContextOptions);
            var group = new AccessRuleGroup { UserId = userId, Operator = AccessRuleGroupOperator.Or };
            group.Rules.Add(new AccessRule { Type = type, Value = value });
            context.AccessRuleGroups.Add(group);
            context.SaveChanges();
        }

        public void SetEnabled(Guid userId, bool enabled)
        {
            using var context = new Smtp4devDbContext(db.ContextOptions);
            context.AppUsers.Single(u => u.Id == userId).IsEnabled = enabled;
            context.SaveChanges();
        }

        public async Task<Guid> AddMessage(string subject, string[] recipients, string mailboxName = "Default", string folderName = MailboxFolder.INBOX, bool withAttachment = false)
        {
            var mime = new MimeMessage();
            mime.From.Add(MailboxAddress.Parse("sender@sender.example"));
            foreach (var r in recipients) mime.To.Add(MailboxAddress.Parse(r));
            mime.Subject = subject;
            var body = new BodyBuilder { TextBody = "Body of " + subject };
            if (withAttachment)
            {
                var image = body.LinkedResources.Add("logo.png", new byte[] { 1, 2, 3, 4 }, new ContentType("image", "png"));
                image.ContentId = "logo";
                body.HtmlBody = $"<html><body>{subject}<img src=\"cid:logo\"></body></html>";
                body.Attachments.Add("secret.txt", System.Text.Encoding.UTF8.GetBytes("SECRET-" + subject), new ContentType("text", "plain"));
            }
            else
            {
                body.HtmlBody = $"<html><body>{subject}</body></html>";
            }

            mime.Body = body.ToMessageBody();

            var builder = new MemoryMessageBuilder { From = "sender@sender.example", ReceivedDate = DateTime.Now };
            foreach (var r in recipients) builder.Recipients.Add(r);
            await using (Stream data = await builder.WriteData())
            {
                mime.WriteTo(data);
            }

            DbModel.Message message = await new MessageConverter(new MimeProcessingService()).ConvertAsync(await builder.ToMessage(), recipients);

            await using var context = new Smtp4devDbContext(db.ContextOptions);
            var mailbox = await context.Mailboxes.Include(m => m.MailboxFolders).SingleOrDefaultAsync(m => m.Name == mailboxName);
            if (mailbox == null)
            {
                mailbox = new Mailbox { Name = mailboxName };
                context.Mailboxes.Add(mailbox);
            }

            var folder = mailbox.MailboxFolders.SingleOrDefault(f => f.Name == folderName);
            if (folder == null)
            {
                folder = new MailboxFolder { Name = folderName, Mailbox = mailbox };
                mailbox.MailboxFolders.Add(folder);
            }

            if (folderName != MailboxFolder.INBOX && mailbox.MailboxFolders.All(f => f.Name != MailboxFolder.INBOX))
            {
                mailbox.MailboxFolders.Add(new MailboxFolder { Name = MailboxFolder.INBOX, Mailbox = mailbox });
            }

            message.Mailbox = mailbox;
            message.MailboxFolder = folder;
            message.IsUnread = true;
            message.ImapUid = ImapUidAllocator.AllocateNextUid(context);
            context.Messages.Add(message);
            await context.SaveChangesAsync();
            return message.Id;
        }

        public DbModel.Message Find(Guid id)
        {
            using var context = new Smtp4devDbContext(db.ContextOptions);
            return context.Messages.AsNoTracking().SingleOrDefault(m => m.Id == id);
        }

        public static HttpContext HttpContextFor(AppUser user) =>
            new DefaultHttpContext { User = user == null ? new System.Security.Claims.ClaimsPrincipal() : AppAuth.CreatePrincipal(user) };

        public MessagesController MessagesControllerFor(AppUser user)
        {
            var context = NewContext();
            var access = new MessageAccessService(context);
            var repository = new MessagesRepository(new ImmediateTaskQueue(), Sender, context, access);
            return new MessagesController(repository, Substitute.For<ISmtp4devServer>(), new MimeProcessingService(), access)
            {
                ControllerContext = new ControllerContext { HttpContext = HttpContextFor(user) },
            };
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
