using LumiSoft.Net.AUTH;
using LumiSoft.Net.IMAP;
using LumiSoft.Net.IMAP.Server;
using LumiSoft.Net.Mail;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.Data;
using Serilog;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Imap;
using Huherko.FakeSmtp.Server.MailAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.IO;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Mail;

namespace Huherko.FakeSmtp.Server
{
    public partial class ImapServer
    {
        class SessionHandler
        {
            private readonly ILogger log = Log.ForContext<SessionHandler>();
            public SessionHandler(IMAP_Session session, ScriptingHost scriptingHost, IOptionsMonitor<ServerOptions> serverOptions, IServiceScopeFactory serviceScopeFactory, IMAP_Server imapServer)
            {
                this.session = session;
                this.imapServer = imapServer;
                session.Create += Session_Create;
                session.Delete += Session_Delete;
                session.Rename += Session_Rename;
                session.Copy += Session_Copy;
                session.Append += Session_Append;
                session.List += Session_List;
                session.LSub += Session_LSub;
                session.Login += Session_Login;
                // AUTHENTICATE PLAIN (RFC 4616): biblioteka domyślnie nie ma żadnego mechanizmu SASL, więc klienci używający
                // AUTH=PLAIN (np. Thunderbird, Outlook) dostawali "Not supported authentication mechanism".
                var plain = new AUTH_SASL_ServerMechanism_Plain(false);
                plain.Authenticate += Session_AuthenticatePlain;
                session.Authentications.Add(plain.Name, plain);
                // RA-008: OAuth2 (XOAUTH2) z tokenem API konta; jedyna droga dla kont z wymaganym passkey.
                var xoauth2 = new AUTH_SASL_ServerMechanism_XOAuth2(false);
                xoauth2.Authenticate += Session_AuthenticateToken;
                session.Authentications.Add(xoauth2.Name, xoauth2);
                session.Fetch += Session_Fetch;
                session.GetMessagesInfo += Session_GetMessagesInfo;
                session.Capabilities.Remove("QUOTA");
                session.Capabilities.Remove("NAMESPACE");
                session.Capabilities.Remove("UTF8=ACCEPT");
                session.Store += Session_Store;
                session.Select += Session_Select;
                session.Search += Session_Search;
                this.scriptingHost = scriptingHost;
                this.serverOptions = serverOptions;
                this.serviceScopeFactory = serviceScopeFactory;
            }

            /// <summary>Tożsamość z LOGIN (etap 8). Null = sesja bez logowania: widok <see cref="MailView.None"/>.</summary>
            private MailIdentity identity;

            /// <summary>
            /// Zakres DI jednego polecenia IMAP z widokiem wyliczonym z bazy w tej chwili (etap 8, ADR-025): wyłączenie konta,
            /// zmiana hasła, roli, uprawnień albo reguł działa od następnego polecenia, jak w Web.
            /// </summary>
            private sealed class CommandScope : IDisposable
            {
                public CommandScope(IServiceScope scope, MailIdentity identity, ServerOptions options)
                {
                    Scope = scope;
                    Repository = scope.ServiceProvider.GetRequiredService<IMessagesRepository>();
                    DbContext = Repository.DbContext;
                    Access = scope.ServiceProvider.GetService<IMessageAccessService>() ?? new MessageAccessService(DbContext);
                    View = MailAccessResolver.ResolveAsync(DbContext, Access, identity, options).GetAwaiter().GetResult();
                }

                public IServiceScope Scope { get; }

                public IMessagesRepository Repository { get; }

                public FakeSmtpDbContext DbContext { get; }

                public IMessageAccessService Access { get; }

                public MailView View { get; }

                public INotificationsSender Notifications => Scope.ServiceProvider.GetService<INotificationsSender>();

                public Huherko.FakeSmtp.Server.Audit.IAuditLog Audit => Scope.ServiceProvider.GetService<Huherko.FakeSmtp.Server.Audit.IAuditLog>() ?? Huherko.FakeSmtp.Server.Audit.NullAuditLog.Instance;

                public void Dispose() => Scope.Dispose();
            }

            private CommandScope OpenCommandScope() =>
                ImapScopes.Open(this.serviceScopeFactory, scope => new CommandScope(scope, this.identity, this.serverOptions.CurrentValue));

            /// <summary>Etap 14: zdarzenie audytu z kontem i adresem klienta tej sesji IMAP.</summary>
            private Huherko.FakeSmtp.Server.Audit.AuditEntry ImapAudit(Huherko.FakeSmtp.Server.Audit.AuditEntry entry) =>
                entry.Actor(this.identity?.UserId, this.identity?.UserName)
                    .Source(Huherko.FakeSmtp.Server.Audit.AuditChannels.Imap, Huherko.FakeSmtp.Server.Audit.AuditLog.FormatIp(session.RemoteEndPoint));

            private static IMAP_r_ServerStatus NoPermission(string tag, string text) =>
                new IMAP_r_ServerStatus(tag, "NO", new IMAP_t_orc_Unknown("NOPERM"), text);

            private const string ModifyDenied = "Permission denied: only administrators can change folders or add messages over IMAP";

            private static IUserFolderService UserFoldersOf(CommandScope command) =>
                command.Scope.ServiceProvider.GetService<IUserFolderService>() ?? new UserFolderService(command.DbContext, command.Access);

            private static IMAP_r_ServerStatus No(string tag, string text) => new IMAP_r_ServerStatus(tag, "NO", text);

            /// <summary>ADR-059: CREATE w drzewie folderów użytkownika (z folderami nadrzędnymi, RFC 3501 6.3.3). <c>null</c> = sukces.</summary>
            private static IMAP_r_ServerStatus CreateUserFolder(CommandScope command, string path, string tag)
            {
                Guid userId = command.View.Principal.UserId.Value;
                var folders = UserFolderResolver.LoadEnsured(command.DbContext, userId);
                if (UserFolderResolver.Resolve(folders, path) != null)
                {
                    return No(tag, $"Folder '{path}' already exists");
                }

                return EnsureUserPath(command, userId, folders, path, tag, out _);
            }

            private static IMAP_r_ServerStatus EnsureUserPath(CommandScope command, Guid userId, List<DbModel.UserFolder> folders, string path, string tag, out Guid? lastId)
            {
                var service = UserFoldersOf(command);
                Guid? parent = null;
                foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var existing = folders.FirstOrDefault(f => f.ParentId == parent && f.NormalizedName == DbModel.UserFolder.NormalizeName(part));
                    if (existing != null)
                    {
                        parent = existing.Id;
                        continue;
                    }

                    var created = service.CreateAsync(userId, parent, part).GetAwaiter().GetResult();
                    if (!created.Succeeded)
                    {
                        lastId = null;
                        return No(tag, created.Errors[0]);
                    }

                    parent = created.Folder.Id;
                    folders.Add(new DbModel.UserFolder { Id = created.Folder.Id, UserId = userId, ParentId = created.Folder.ParentId, Name = created.Folder.Name, NormalizedName = DbModel.UserFolder.NormalizeName(created.Folder.Name) });
                }

                lastId = parent;
                return null;
            }


            private void Session_Create(object sender, IMAP_e_Folder e)
            {
                var folderName = ImapFolderNames.Normalize(e.Folder);
                if (string.IsNullOrEmpty(folderName))
                {
                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", "Invalid folder name");
                    return;
                }

                using (var command = OpenCommandScope())
                {
                    if (command.View.UsesUserFolders)
                    {
                        var failure = CreateUserFolder(command, folderName, e.Response.CommandTag);
                        if (failure != null)
                        {
                            e.Response = failure;
                        }

                        return;
                    }

                    if (!command.View.CanModifyMailbox)
                    {
                        e.Response = NoPermission(e.Response.CommandTag, ModifyDenied);
                        return;
                    }

                    var scope = command.Scope;
                    var dbContext = command.DbContext;
                    var mailbox = GetMailbox(dbContext, command.View);

                    if (mailbox.MailboxFolders.Any(f => f.Name == folderName))
                    {
                        e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", $"Folder '{folderName}' already exists");
                        return;
                    }

                    // Create any superior hierarchical names that are needed (RFC 3501 6.3.3)
                    foreach (var name in ImapFolderNames.GetAncestors(folderName).Append(folderName)
                        .Where(n => !mailbox.MailboxFolders.Any(f => f.Name == n)))
                    {
                        log.Information("Creating folder {folder} in mailbox {mailboxName}", name, mailbox.Name);
                        mailbox.MailboxFolders.Add(new MailboxFolder
                        {
                            Name = name,
                            MailboxId = mailbox.Id,
                            Mailbox = mailbox
                        });
                    }

                    try
                    {
                        dbContext.SaveChanges();
                    }
                    catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
                    {
                        log.Information(ex, "Folder {folder} was created concurrently in mailbox {mailboxName}", folderName, mailbox.Name);
                        e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", $"Folder '{folderName}' already exists");
                        return;
                    }

                    NotifyMessagesChanged(scope, mailbox.Name);
                    NotifyFoldersChanged(scope, mailbox.Name);
                }
            }

            /// <summary>ADR-059: DELETE własnego folderu użytkownika; wiadomości z folderu trafiają do Elementów usuniętych. <c>null</c> = sukces.</summary>
            private IMAP_r_ServerStatus DeleteUserFolder(CommandScope command, string folderName, string tag)
            {
                Guid userId = command.View.Principal.UserId.Value;
                var folders = UserFolderResolver.LoadEnsured(command.DbContext, userId);
                var folder = UserFolderResolver.Resolve(folders, folderName);
                if (folder == null)
                {
                    return No(tag, $"Folder '{folderName}' does not exist");
                }

                if (folder.Kind != DbModel.UserFolderKind.Custom)
                {
                    return No(tag, $"Folder '{folderName}' cannot be deleted");
                }

                string selected = ImapFolderNames.Normalize(this.session.SelectedFolderName);
                if (!string.IsNullOrEmpty(selected) && UserFolderResolver.Resolve(folders, selected)?.Id == folder.Id)
                {
                    return No(tag, $"Folder '{folderName}' is currently selected");
                }

                if (folders.Any(f => f.ParentId == folder.Id))
                {
                    return No(tag, $"Folder '{folderName}' has inferior hierarchical names");
                }

                var result = UserFoldersOf(command).DeleteAsync(userId, folder.Id).GetAwaiter().GetResult();
                return result.Succeeded ? null : No(tag, result.Errors[0]);
            }

            /// <summary>ADR-059: RENAME własnego folderu użytkownika (także przeniesienie pod inny folder). <c>null</c> = sukces.</summary>
            private IMAP_r_ServerStatus RenameUserFolder(CommandScope command, string currentName, string newName, string tag)
            {
                Guid userId = command.View.Principal.UserId.Value;
                var folders = UserFolderResolver.LoadEnsured(command.DbContext, userId);
                var folder = UserFolderResolver.Resolve(folders, currentName);
                if (folder == null)
                {
                    return No(tag, $"Folder '{currentName}' does not exist");
                }

                if (folder.Kind != DbModel.UserFolderKind.Custom)
                {
                    return No(tag, $"Folder '{currentName}' cannot be renamed");
                }

                if (UserFolderResolver.Resolve(folders, newName) != null)
                {
                    return No(tag, $"Folder '{newName}' already exists");
                }

                string selected = ImapFolderNames.Normalize(this.session.SelectedFolderName);
                var selectedFolder = string.IsNullOrEmpty(selected) ? null : UserFolderResolver.Resolve(folders, selected);
                for (var f = selectedFolder; f != null; f = f.ParentId == null ? null : folders.FirstOrDefault(x => x.Id == f.ParentId))
                {
                    if (f.Id == folder.Id)
                    {
                        return No(tag, $"Folder '{currentName}' or one of its descendants is currently selected");
                    }
                }

                string[] parts = newName.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length == 0)
                {
                    return No(tag, "Invalid new folder name");
                }

                Guid? parentId = null;
                if (parts.Length > 1)
                {
                    var failure = EnsureUserPath(command, userId, folders, string.Join("/", parts.Take(parts.Length - 1)), tag, out parentId);
                    if (failure != null)
                    {
                        return failure;
                    }
                }

                var result = UserFoldersOf(command).UpdateAsync(userId, folder.Id, parts[^1], parentId, parentSpecified: true).GetAwaiter().GetResult();
                return result.Succeeded ? null : No(tag, result.Errors[0]);
            }

            private void Session_Delete(object sender, IMAP_e_Folder e)
            {
                var folderName = ImapFolderNames.Normalize(e.Folder);
                if (ImapFolderNames.IsDefaultFolder(folderName))
                {
                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", $"Folder '{folderName}' cannot be deleted");
                    return;
                }

                using (var command = OpenCommandScope())
                {
                    if (command.View.UsesUserFolders)
                    {
                        e.Response = DeleteUserFolder(command, folderName, e.Response.CommandTag) ?? e.Response;
                        return;
                    }

                    if (!command.View.CanModifyMailbox)
                    {
                        e.Response = NoPermission(e.Response.CommandTag, ModifyDenied);
                        return;
                    }

                    var dbContext = command.DbContext;
                    var mailbox = GetMailbox(dbContext, command.View);

                    var folder = mailbox.MailboxFolders.FirstOrDefault(f => f.Name == folderName);
                    if (folder == null)
                    {
                        e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", $"Folder '{folderName}' does not exist");
                        return;
                    }

                    if (ImapFolderNames.Normalize(this.session.SelectedFolderName) == folderName)
                    {
                        e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", $"Folder '{folderName}' is currently selected");
                        return;
                    }

                    if (mailbox.MailboxFolders.Any(f => ImapFolderNames.IsDescendantOf(f.Name, folderName)))
                    {
                        e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", $"Folder '{folderName}' has inferior hierarchical names");
                        return;
                    }

                    log.Information("Deleting folder {folder} in mailbox {mailboxName}", folderName, mailbox.Name);
                    var removed = dbContext.Messages.Where(m => m.MailboxFolderId == folder.Id).ToList();

                    // Etap 8: odbiorcy liczeni przed usunięciem (jak w Web), więc zdarzenie dostaje też użytkownik,
                    // któremu usunięcie zabrało ostatnią widoczną wiadomość mailboxa.
                    var notifications = command.Notifications;
                    var audienceBefore = notifications?.GetAudienceAsync(dbContext, removed.Select(m => m.Id).ToArray()).GetAwaiter().GetResult()
                        ?? Array.Empty<Guid>();

                    dbContext.Messages.RemoveRange(removed);
                    dbContext.MailboxFolders.Remove(folder);
                    dbContext.SaveChanges();

                    command.Audit.RecordAsync(ImapAudit(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.FolderDeleted))
                        .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.Folder, $"{mailbox.Name}/{folderName}", folderName)
                        .With("mailbox", mailbox.Name)
                        .With("messageCount", removed.Count)).GetAwaiter().GetResult();

                    if (notifications != null)
                    {
                        var audienceAfter = notifications.GetMailboxAudienceAsync(dbContext, mailbox.Name).GetAwaiter().GetResult();
                        var audience = audienceBefore.Union(audienceAfter).ToArray();
                        notifications.SendMessagesChangedAsync(mailbox.Name, audience).Wait();
                        notifications.SendFoldersChangedAsync(mailbox.Name, audience).Wait();
                    }
                }
            }

            private void Session_Rename(object sender, IMAP_e_Rename e)
            {
                var currentName = ImapFolderNames.Normalize(e.CurrentFolder);
                var newName = ImapFolderNames.Normalize(e.NewFolder);

                if (ImapFolderNames.IsDefaultFolder(currentName))
                {
                    e.Response = new IMAP_r_ServerStatus(e.CmdTag, "NO", $"Folder '{currentName}' cannot be renamed");
                    return;
                }

                if (string.IsNullOrEmpty(newName) || newName == currentName || ImapFolderNames.IsDescendantOf(newName, currentName))
                {
                    e.Response = new IMAP_r_ServerStatus(e.CmdTag, "NO", "Invalid new folder name");
                    return;
                }

                using (var command = OpenCommandScope())
                {
                    if (command.View.UsesUserFolders)
                    {
                        e.Response = RenameUserFolder(command, currentName, newName, e.CmdTag) ?? new IMAP_r_ServerStatus(e.CmdTag, "OK", "RENAME completed");
                        return;
                    }

                    if (!command.View.CanModifyMailbox)
                    {
                        e.Response = NoPermission(e.CmdTag, ModifyDenied);
                        return;
                    }

                    if (HasSelectedFolderInRenameScope(command.View.MailboxName, currentName))
                    {
                        e.Response = new IMAP_r_ServerStatus(e.CmdTag, "NO", $"Folder '{currentName}' or one of its descendants is currently selected");
                        return;
                    }

                    var scope = command.Scope;
                    var dbContext = command.DbContext;
                    var mailbox = GetMailbox(dbContext, command.View);

                    var folder = mailbox.MailboxFolders.FirstOrDefault(f => f.Name == currentName);
                    if (folder == null)
                    {
                        e.Response = new IMAP_r_ServerStatus(e.CmdTag, "NO", $"Folder '{currentName}' does not exist");
                        return;
                    }

                    if (ImapFolderNames.HasRenameCollision(mailbox.MailboxFolders.Select(f => f.Name), currentName, newName))
                    {
                        e.Response = new IMAP_r_ServerStatus(e.CmdTag, "NO", $"Renaming '{currentName}' would overwrite an existing folder");
                        return;
                    }

                    log.Information("Renaming folder {folder} to {newFolder} in mailbox {mailboxName}", currentName, newName, mailbox.Name);

                    // Create superior hierarchical names
                    foreach (var ancestorName in ImapFolderNames.GetAncestors(newName)
                        .Where(n => !mailbox.MailboxFolders.Any(f => f.Name == n)))
                    {
                        mailbox.MailboxFolders.Add(new MailboxFolder
                        {
                            Name = ancestorName,
                            MailboxId = mailbox.Id,
                            Mailbox = mailbox
                        });
                    }

                    // Inferior hierarchical names must also be renamed (RFC 3501 6.3.5)
                    foreach (var descendant in mailbox.MailboxFolders.Where(f => ImapFolderNames.IsDescendantOf(f.Name, currentName)))
                    {
                        descendant.Name = newName + descendant.Name.Substring(currentName.Length);
                    }
                    folder.Name = newName;

                    try
                    {
                        dbContext.SaveChanges();
                    }
                    catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
                    {
                        log.Information(ex, "Folder {folder} could not be renamed to {newFolder} because the name was taken concurrently", currentName, newName);
                        e.Response = new IMAP_r_ServerStatus(e.CmdTag, "NO", $"Folder '{newName}' already exists");
                        return;
                    }

                    NotifyMessagesChanged(scope, mailbox.Name);
                    NotifyFoldersChanged(scope, mailbox.Name);
                }

                e.Response = new IMAP_r_ServerStatus(e.CmdTag, "OK", "RENAME completed");
            }

            private void Session_Copy(object sender, IMAP_e_Copy e)
            {
                var targetFolderName = ImapFolderNames.Normalize(e.TargetFolder);

                using (var command = OpenCommandScope())
                {
                    if (command.View.UsesUserFolders)
                    {
                        // ADR-059: COPY dodaje drugie umieszczenie wiadomości w folderze użytkownika (bez fizycznej kopii).
                        var userFolders = UserFolderResolver.LoadEnsured(command.DbContext, command.View.Principal.UserId.Value);
                        var target = UserFolderResolver.Resolve(userFolders, targetFolderName);
                        if (target == null)
                        {
                            e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", new IMAP_t_orc_Unknown("TRYCREATE"), $"Folder '{targetFolderName}' does not exist");
                            return;
                        }

                        var ids = e.MessagesInfo.Select(m => new Guid(m.ID)).ToList();
                        var visible = command.View.GetMessages(command.DbContext, ImapFolderNames.Normalize(e.SourceFolder))
                            .Where(m => ids.Contains(m.Id)).Select(m => m.Id).ToList();
                        UserFoldersOf(command).MoveAsync(command.View.Principal, visible, target.Id, copy: true).GetAwaiter().GetResult();
                        log.Information("Copied {count} message(s) to folder {targetFolder} in the user's view", visible.Count, targetFolderName);
                        return;
                    }

                    if (!command.View.CanModifyMailbox)
                    {
                        e.Response = NoPermission(e.Response.CommandTag, ModifyDenied);
                        return;
                    }

                    var dbContext = command.DbContext;
                    var mailbox = GetMailbox(dbContext, command.View);
                    var targetFolder = mailbox.MailboxFolders.FirstOrDefault(f => f.Name == targetFolderName);
                    if (targetFolder == null)
                    {
                        e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", new IMAP_t_orc_Unknown("TRYCREATE"), $"Folder '{targetFolderName}' does not exist");
                        return;
                    }

                    var sourceIds = e.MessagesInfo.Select(m => new Guid(m.ID)).ToList();
                    // Źródło tylko z widoku sesji (wybrany folder), nie z całej bazy.
                    var visibleSourceIds = command.View.GetMessages(dbContext, ImapFolderNames.Normalize(e.SourceFolder))
                        .Where(m => sourceIds.Contains(m.Id)).Select(m => m.Id).ToList();
                    var sourceMessages = dbContext.Messages
                        .Include(m => m.Session)
                        .Include(m => m.Recipients)
                        .Where(m => visibleSourceIds.Contains(m.Id))
                        .OrderBy(m => m.ImapUid)
                        .ToList();
                    var copiedIds = new List<Guid>();
                    foreach (var source in sourceMessages)
                    {
                        var copiedMessage = new DbModel.Message
                        {
                            Id = Guid.NewGuid(),
                            ImapUid = ImapUidAllocator.AllocateNextUid(dbContext),
                            Mailbox = mailbox,
                            MailboxFolder = targetFolder,
                            MailboxFolderId = targetFolder.Id,
                            Session = source.Session,
                            From = source.From,
                            To = source.To,
                            DeliveredTo = source.DeliveredTo,
                            ReceivedDate = source.ReceivedDate,
                            Subject = source.Subject,
                            Data = source.Data,
                            MimeParseError = source.MimeParseError,
                            SessionEncoding = source.SessionEncoding,
                            AttachmentCount = source.AttachmentCount,
                            IsUnread = source.IsUnread,
                            RelayError = source.RelayError,
                            SecureConnection = source.SecureConnection,
                            EightBitTransport = source.EightBitTransport,
                            HasBareLineFeed = source.HasBareLineFeed,
                            MimeMetadata = source.MimeMetadata,
                            BodyText = source.BodyText
                        };
                        Acl.MessageAclDataBuilder.CopyTo(source, copiedMessage);
                        dbContext.Messages.Add(copiedMessage);
                        copiedIds.Add(copiedMessage.Id);
                    }

                    dbContext.SaveChanges();
                    command.Notifications?.NotifyMessagesChangedAsync(dbContext, mailbox.Name, copiedIds).Wait();
                    log.Information("Copied {count} message(s) from folder {sourceFolder} to folder {targetFolder}", sourceMessages.Count, e.SourceFolder, targetFolderName);
                }
            }

            private void Session_Append(object sender, IMAP_e_Append e)
            {
                var folderName = ImapFolderNames.Normalize(e.Folder);
                string appendMailboxName;
                using (var command = OpenCommandScope())
                {
                    if (!command.View.CanModifyMailbox)
                    {
                        e.Response = NoPermission(e.Response.CommandTag, ModifyDenied);
                        return;
                    }

                    appendMailboxName = command.View.MailboxName;
                    if (!command.View.FolderExists(command.DbContext, folderName))
                    {
                        appendMailboxName = null;
                    }
                }

                if (appendMailboxName != null)
                {
                    // Provide a memory stream for the IMAP server to write message data to
                    var messageStream = new MemoryStream();
                    e.Stream = messageStream;

                    // Subscribe to the Completed event to process the message after data is received
                    e.Completed += (completedSender, completedArgs) =>
                    {
                        try
                        {
                            using (var scope = this.serviceScopeFactory.CreateScope())
                            {
                                var messagesRepository = scope.ServiceProvider.GetService<IMessagesRepository>();
                                if (messagesRepository == null)
                                {
                                    log.Error("IMAP APPEND failed - MessagesRepository service not available");
                                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", "Internal server error during message processing");
                                    return;
                                }

                                var dbContext = messagesRepository.DbContext;
                                if (dbContext == null)
                                {
                                    log.Error("IMAP APPEND failed - Database context not available");
                                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", "Internal server error during message processing");
                                    return;
                                }

                                // Read message data from stream
                                messageStream.Position = 0;
                                byte[] messageData = messageStream.ToArray();

                                if (messageData.Length == 0)
                                {
                                    log.Error("IMAP APPEND failed - No message data received in stream");
                                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", "No message data received");
                                    return;
                                }

                                // Parse the message
                                var mail = Mail_Message.ParseFromByte(messageData);

                                // Convert to our Message entity
                                var message = new DbModel.Message
                                {
                                    Id = Guid.NewGuid(),
                                    Data = messageData,
                                    ReceivedDate = e.InternalDate != DateTime.MinValue ? e.InternalDate : DateTime.UtcNow,
                                    From = mail.From?.ToString() ?? "",
                                    To = mail.To?.ToString() ?? "",
                                    Subject = mail.Subject ?? "",
                                    IsUnread = !e.Flags.Contains("Seen", StringComparer.OrdinalIgnoreCase),
                                    AttachmentCount = mail.Attachments.Count()
                                };
                                Acl.MessageAclDataBuilder.Populate(message, new Acl.MessageAclInput
                                {
                                    Source = DbModel.MessageAclDataSource.ImapAppend,
                                    Data = messageData,
                                });

                                // Find the mailbox and folder
                                var mailboxName = appendMailboxName;
                                var mailbox = dbContext.Mailboxes.Include(m => m.MailboxFolders)
                                    .FirstOrDefault(m => m.Name == mailboxName);

                                if (mailbox == null)
                                {
                                    log.Error("IMAP APPEND failed - Mailbox not found. MailboxName: {mailboxName}", mailboxName);
                                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", "Internal server error during message processing");
                                    return;
                                }

                                var folder = mailbox.MailboxFolders?.FirstOrDefault(f => f.Name == folderName);
                                if (folder == null)
                                {
                                    log.Error("Folder {folder} not found in mailbox {mailboxName}", folderName, mailboxName);
                                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", new IMAP_t_orc_Unknown("TRYCREATE"), $"Folder '{folderName}' does not exist");
                                    return;
                                }

                                message.Mailbox = mailbox;
                                message.MailboxFolder = folder;
                                message.MailboxFolderId = folder.Id;

                                message.ImapUid = ImapUidAllocator.AllocateNextUid(dbContext);

                                dbContext.SaveChanges();

                                messagesRepository.AddMessage(message).Wait();

                                e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "OK", $"APPEND completed");
                                log.Information("Successfully appended message to folder {folder} with UID {uid}", e.Folder, message.ImapUid);
                            }
                        }
                        catch (Exception ex)
                        {
                            log.Error(ex, "Error processing APPEND command for folder {folder}", e.Folder);
                            e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", "Internal server error during message processing");
                        }
                        finally
                        {
                            messageStream?.Dispose();
                        }
                    };
                }
                else
                {
                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", new IMAP_t_orc_Unknown("TRYCREATE"), $"Folder '{folderName}' does not exist");
                }
            }

            private void Session_Search(object sender, IMAP_e_Search e)
            {
                try
                {
                    using (var command = OpenCommandScope())
                    {
                        var condition = new ImapSearchTranslator(UserReadState.Unread(command.DbContext, command.View.Principal.UserId), command.View.Principal).Translate(e.Criteria);
                        var folderName = ImapFolderNames.Normalize(this.session.SelectedFolderName ?? MailboxFolder.INBOX);
                        // Zakres ACL (User) albo mailbox/folder sesji jest pierwszym warunkiem, kryteria SEARCH dopiero po nim.
                        foreach (long uid in command.View.GetMessages(command.DbContext, folderName).Where(condition)
                            .OrderBy(m => m.ImapUid).Select(m => m.ImapUid).ToList())
                        {
                            e.AddMessage(uid);
                        }
                    }
                }
                catch (ImapSearchCriteriaNotSupportedException ex)
                {
                    e.Response = new IMAP_r_ServerStatus(e.Response.CommandTag, "NO", ex.Message);
                }




            }

            private void Session_Select(object sender, IMAP_e_Select e)
            {
                var folderName = ImapFolderNames.Normalize(e.Folder);
                MailView view;
                bool exists;
                using (var command = OpenCommandScope())
                {
                    view = command.View;
                    exists = view.FolderExists(command.DbContext, folderName);
                }

                // Folder spoza widoku (np. folder mailboxa dla User) = ta sama odpowiedź co folder nieistniejący.
                if (!exists)
                {
                    e.ErrorResponse = new IMAP_r_ServerStatus(e.CmdTag, "NO", $"Folder '{folderName}' does not exist");
                    return;
                }

                e.Flags.Clear();
                e.Flags.Add("\\Deleted");
                e.Flags.Add("\\Seen");
                if (view.UsesUserFolders)
                {
                    e.Flags.Add("\\Flagged");
                }

                // PERMANENTFLAGS tylko to, co sesja może zmienić (uprawnienia nadane przez administratora).
                // ADR-059: User zawsze może usuwać indywidualnie (\Deleted = Elementy usunięte / usunięcie z jego widoku) i oznaczać \Flagged.
                e.PermanentFlags.Clear();
                if (view.CanDelete || view.UsesUserFolders)
                {
                    e.PermanentFlags.Add("\\Deleted");
                }

                if (view.UsesUserFolders)
                {
                    e.PermanentFlags.Add("\\Flagged");
                }

                if (view.CanMarkRead)
                {
                    e.PermanentFlags.Add("\\Seen");
                }

                e.IsReadOnly = view.IsReadOnly;

                // UIDVALIDITY. IMAP UIDs come from a global counter and are never reused, so a constant is sufficient
                // for mailbox folders; the virtual INBOX of a User changes with the user's rules (ADR-025).
                e.FolderUID = view.GetUidValidity(folderName);
            }

            private bool VisibleInSelectedFolder(CommandScope command, Guid id) =>
                command.View.GetMessages(command.DbContext, ImapFolderNames.Normalize(this.session.SelectedFolderName ?? MailboxFolder.INBOX)).Any(m => m.Id == id);

            private void Session_Store(object sender, IMAP_e_Store e)
            {
                bool flagged = e.Flags.Contains("Flagged", StringComparer.OrdinalIgnoreCase);
                if (e.FlagsSetType == IMAP_Flags_SetType.Remove)
                {
                    // Zdejmowanie flag nie jest zapisywane (jak w upstream), poza \Flagged w widoku użytkownika (ADR-059).
                    if (!flagged)
                    {
                        return;
                    }

                    using (var removal = OpenCommandScope())
                    {
                        Guid removeId = new Guid(e.MessageInfo.ID);
                        if (removal.View.UsesUserFolders && VisibleInSelectedFolder(removal, removeId))
                        {
                            UserFoldersOf(removal).SetImportantAsync(removal.View.Principal, new[] { removeId }, false).GetAwaiter().GetResult();
                        }
                    }

                    return;
                }

                if (e.FlagsSetType != IMAP_Flags_SetType.Add && e.FlagsSetType != IMAP_Flags_SetType.Replace)
                {
                    return;
                }

                bool markRead = e.Flags.Contains("Seen", StringComparer.OrdinalIgnoreCase);
                bool delete = e.Flags.Contains("Deleted", StringComparer.OrdinalIgnoreCase);
                bool replace = e.FlagsSetType == IMAP_Flags_SetType.Replace;
                if (!markRead && !delete && !flagged && !replace)
                {
                    return;
                }

                bool IsUserFolderView(CommandScope c) => c.View.UsesUserFolders;

                using (var command = OpenCommandScope())
                {
                    var view = command.View;

                    // Uprawnienia od administratora (decyzja właściciela nr 1) egzekwowane także w IMAP.
                    // FETCH BODY[] bez PEEK też trafia tutaj (niejawne \Seen); odmowa jest wtedy cicha.
                    if ((markRead && !view.CanMarkRead) || (delete && !view.CanDelete && !IsUserFolderView(command)))
                    {
                        e.Response = NoPermission(e.Response.CommandTag,
                            delete && !view.CanDelete ? "Permission denied: deleting messages is not allowed for this account"
                                : "Permission denied: marking messages as read is not allowed for this account");
                        return;
                    }

                    Guid id = new Guid(e.MessageInfo.ID);
                    string folderName = ImapFolderNames.Normalize(this.session.SelectedFolderName ?? MailboxFolder.INBOX);
                    if (!view.GetMessages(command.DbContext, folderName).Any(m => m.Id == id))
                    {
                        // Wiadomość zniknęła z widoku (usunięta albo poza zakresem po zmianie reguł): nic nie zmieniamy.
                        return;
                    }

                    // Operacje przez warianty *InScope: zakres jest sprawdzany drugi raz w tym samym zapytaniu,
                    // a powiadomienia SignalR idą po ID (odbiorcy liczeni przed usunięciem).
                    if (markRead)
                    {
                        command.Repository.MarkMessageReadInScope(id, view.Principal).Wait();
                    }

                    if (IsUserFolderView(command))
                    {
                        var folderService = UserFoldersOf(command);
                        if (flagged || replace)
                        {
                            folderService.SetImportantAsync(view.Principal, new[] { id }, flagged).GetAwaiter().GetResult();
                        }

                        if (delete)
                        {
                            // ADR-059: \Deleted w widoku użytkownika = indywidualne usunięcie (do Elementów usuniętych, a z nich z jego widoku).
                            folderService.TrashAsync(view.Principal, new[] { id }).GetAwaiter().GetResult();
                        }

                        return;
                    }

                    if (delete)
                    {
                        // Jak w upstream: \Deleted usuwa od razu, EXPUNGE tylko zdejmuje wiadomość z sesji.
                        var info = Huherko.FakeSmtp.Server.Audit.MessageAudit.DescribeAsync(command.Access.ApplyScope(command.DbContext.Messages.AsNoTracking(), view.Principal), id)
                            .GetAwaiter().GetResult();
                        if (command.Repository.DeleteMessageInScope(id, view.Principal).GetAwaiter().GetResult())
                        {
                            command.Audit.RecordAsync(ImapAudit(Huherko.FakeSmtp.Server.Audit.MessageAudit.Deleted(id, info))).GetAwaiter().GetResult();
                        }
                    }
                }
            }

            private readonly ScriptingHost scriptingHost;
            private readonly IOptionsMonitor<ServerOptions> serverOptions;
            private readonly IServiceScopeFactory serviceScopeFactory;
            private readonly IMAP_Session session;
            private readonly IMAP_Server imapServer;

            private void Session_GetMessagesInfo(object sender, IMAP_e_MessagesInfo e)
            {
                using (var command = OpenCommandScope())
                {
                    e.UidNext = ImapUidAllocator.GetNextUid(command.DbContext);
                    var unreadFor = UserReadState.Unread(command.DbContext, command.View.Principal.UserId);
                    var unreadIds = command.View.GetMessages(command.DbContext, ImapFolderNames.Normalize(e.Folder))
                        .Where(unreadFor).Select(m => m.Id).ToList().ToHashSet();
                    bool allRecipients = command.View.Principal.CanViewAllRecipients; // ADR-091: the size without the Bcc headers
                    var messages = command.View.GetMessages(command.DbContext, ImapFolderNames.Normalize(e.Folder))
                        .OrderBy(m => m.ImapUid)
                        .Select(m => new { m.Id, m.ImapUid, Size = m.Data.Length - (allRecipients ? 0 : m.HiddenHeaderLength ?? 0), m.ReceivedDate })
                        .ToList();
                    HashSet<Guid> flaggedIds = new HashSet<Guid>();
                    if (command.View.UsesUserFolders)
                    {
                        Guid uid = command.View.Principal.UserId.Value;
                        flaggedIds = command.DbContext.UserMessageStates.Where(st => st.UserId == uid && st.IsImportant).Select(st => st.MessageId).ToList().ToHashSet();
                    }
                    foreach (var message in messages)
                    {
                        List<string> flags = new List<string>();
                        if (!unreadIds.Contains(message.Id))
                        {
                            flags.Add("Seen");
                        }

                        if (flaggedIds.Contains(message.Id))
                        {
                            flags.Add("Flagged");
                        }

                        e.MessagesInfo.Add(new IMAP_MessageInfo(message.Id.ToString(), message.ImapUid, flags.ToArray(), message.Size, message.ReceivedDate));
                    }
                }
            }

            private static Mailbox GetMailbox(FakeSmtpDbContext dbContext, MailView view)
            {
                var mailboxName = view.MailboxName;
                return dbContext.Mailboxes.Include(m => m.MailboxFolders).Single(m => m.Name == mailboxName);
            }

            private List<(string Name, string[] Attributes)> GetMatchingFolders(string referenceName, string pattern)
            {
                if (string.IsNullOrEmpty(pattern))
                {
                    return new List<(string Name, string[] Attributes)>
                    {
                        (referenceName ?? string.Empty, new[] { "\\Noselect" })
                    };
                }

                using (var command = OpenCommandScope())
                {
                    // User widzi tylko wirtualny INBOX; brak dostępu = pusta lista.
                    var folderNames = command.View.GetFolderNames(command.DbContext)
                        .OrderBy(SortDefaultFoldersFirst).ThenBy(f => f, StringComparer.Ordinal)
                        .ToList();
                    var foldersWithChildren = folderNames
                        .SelectMany(ImapFolderNames.GetAncestors)
                        .ToHashSet(StringComparer.Ordinal);

                    // ADR-059: atrybuty special-use (\Sent, \Trash, ...) dla folderów systemowych użytkownika.
                    var specialUse = new Dictionary<string, string[]>(StringComparer.Ordinal);
                    if (command.View.UsesUserFolders)
                    {
                        foreach (var (path, folder) in UserFolderResolver.Paths(UserFolderResolver.LoadEnsured(command.DbContext, command.View.Principal.UserId.Value)))
                        {
                            specialUse[UserFolderResolver.ImapName(folder, path)] = UserFolderResolver.SpecialUse(folder.Kind);
                        }
                    }

                    return folderNames
                        .Where(f => ImapFolderNames.IsMatch(f, referenceName, pattern))
                        .Select(f => (f, new[] { foldersWithChildren.Contains(f) ? "\\HasChildren" : "\\HasNoChildren" }
                            .Concat(specialUse.TryGetValue(f, out var attributes) ? attributes : Array.Empty<string>()).ToArray()))
                        .ToList();
                }
            }

            private static int SortDefaultFoldersFirst(string folderName)
            {
                if (folderName == MailboxFolder.INBOX)
                {
                    return 0;
                }

                if (folderName == MailboxFolder.SENT)
                {
                    return 1;
                }

                return 2;
            }

            private static void NotifyMessagesChanged(IServiceScope scope, string mailboxName)
            {
                // Tylko operacje administratora na folderach (CREATE/RENAME), które nie usuwają wiadomości: odbiorcy =
                // widzący cokolwiek w mailboxie. Usuwanie, flagi i COPY/APPEND powiadamiają po ID (etap 8, ADR-025).
                scope.ServiceProvider.GetService<INotificationsSender>()?.NotifyMailboxMessagesChangedAsync(
                    scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>(), mailboxName).Wait();
            }

            private static void NotifyFoldersChanged(IServiceScope scope, string mailboxName)
            {
                scope.ServiceProvider.GetService<INotificationsSender>()?.NotifyFoldersChangedAsync(
                    scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>(), mailboxName).Wait();
            }

            private bool HasSelectedFolderInRenameScope(string mailboxName, string folderName)
            {
                foreach (var activeSession in this.imapServer.Sessions.ToArray().OfType<IMAP_Session>())
                {
                    var selectedFolderName = activeSession.SelectedFolderName;
                    if (string.IsNullOrEmpty(selectedFolderName))
                    {
                        continue;
                    }

                    string selectedMailboxName;
                    try
                    {
                        selectedMailboxName = GetMailboxName(activeSession);
                    }
                    catch (ObjectDisposedException)
                    {
                        continue;
                    }

                    if (!string.Equals(selectedMailboxName, mailboxName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    selectedFolderName = ImapFolderNames.Normalize(selectedFolderName);
                    if (selectedFolderName == folderName || ImapFolderNames.IsDescendantOf(selectedFolderName, folderName))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static bool IsUniqueConstraintViolation(DbUpdateException exception)
            {
                return exception.GetBaseException() is SqliteException sqliteException
                    && sqliteException.SqliteExtendedErrorCode == 2067;
            }

            private string GetMailboxName(IMAP_Session session)
            {
                // Mailbox innej sesji (blokada RENAME wybranego folderu): Administrator i anonimowy jak w upstream;
                // wirtualny INBOX User nie może być celem RENAME (folder domyślny).
                return MailAccessResolver.GetLegacyMailboxName(session.AuthenticatedUserIdentity?.Name, this.serverOptions.CurrentValue);
            }

            private void Session_Fetch(object sender, IMAP_e_Fetch e)
            {
                using (var command = OpenCommandScope())
                {
                    // ID pochodzą z listy sesji (SELECT), ale FETCH sprawdza je ponownie w widoku: zakres ACL dla User,
                    // mailbox i folder sesji dla Administratora. Wiadomość spoza widoku nie zwraca danych (etap 8, wym. 24).
                    var ids = e.MessagesInfo.Select(m => new Guid(m.ID)).ToList();
                    string folderName = ImapFolderNames.Normalize(this.session.SelectedFolderName ?? MailboxFolder.INBOX);
                    var visible = command.View.GetMessages(command.DbContext, folderName)
                        .Where(m => ids.Contains(m.Id))
                        .ToDictionary(m => m.Id.ToString());

                    if (visible.Count > 0)
                    {
                        // ADR-088: FETCH to odczyt wiadomości; jeden wpis zbiorczy na polecenie (metadane, bez treści).
                        Huherko.FakeSmtp.Server.Audit.MessageReadAudit.RecordAsync(command.Access, command.Audit, command.View.Principal,
                            visible.Values.Select(m => m.Id).ToArray(), Huherko.FakeSmtp.Server.Audit.MessageReadAudit.Kinds.Fetch,
                            actorId: this.identity?.UserId, actorName: this.identity?.UserName,
                            channel: Huherko.FakeSmtp.Server.Audit.AuditChannels.Imap,
                            sourceIp: Huherko.FakeSmtp.Server.Audit.AuditLog.FormatIp(session.RemoteEndPoint)).GetAwaiter().GetResult();
                    }

                    foreach (var msgInfo in e.MessagesInfo)
                    {
                        if (visible.TryGetValue(msgInfo.ID, out var dbMessage))
                        {
                            byte[] data = Acl.HiddenRecipientHeaders.ForPrincipal(dbMessage.Data, command.View.Principal); // ADR-091
                            e.AddData(msgInfo, ParseForFetch(data, msgInfo.ID));
                        }
                    }
                }
            }

            /// <summary>
            /// S8-002: an exception from the parser inside the FETCH event left the command without any tagged response (the client hung
            /// until its own timeout). A message that cannot be parsed is answered as a plain text body with its headers removed instead.
            /// </summary>
            private Mail_Message ParseForFetch(byte[] data, string messageId)
            {
                try
                {
                    return Mail_Message.ParseFromByte(data);
                }
                catch (Exception ex)
                {
                    log.Warning(ex, "IMAP FETCH: message {messageId} cannot be parsed as MIME, answering it as plain text", messageId);
                    string text = System.Text.Encoding.UTF8.GetString(data);
                    int split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    string headers = split < 0 ? text : text.Substring(0, split);
                    string body = split < 0 ? string.Empty : text.Substring(split);
                    string safeHeaders = string.Join("\r\n", headers.Split(new[] { "\r\n" }, StringSplitOptions.None)
                        .Where(l => l.IndexOf(':') > 0 && !string.IsNullOrWhiteSpace(l.Substring(0, l.IndexOf(':')))   // a line without a name is what the parser rejects
                            && !l.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) && !l.StartsWith(" ") && !l.StartsWith("\t")));
                    return Mail_Message.ParseFromByte(System.Text.Encoding.UTF8.GetBytes(safeHeaders + "\r\nContent-Type: text/plain; charset=utf-8" + (split < 0 ? "\r\n\r\n" : body)));
                }
            }

            /// <summary>R5-006: przy ImapSecureConnectionRequired hasło ani token nie są przyjmowane w jawnym tekście.</summary>
            private bool SecureConnectionMissing()
            {
                if (!this.serverOptions.CurrentValue.ImapSecureConnectionRequired || session.IsSecureConnection
                    || session.Certificate == null)
                {
                    return false;
                }

                log.Warning("IMAP sign-in refused: a secure connection is required (STARTTLS or implicit TLS). RemoteEndpoint: {remoteEndpoint}", session.RemoteEndPoint);
                return true;
            }

            private void Session_AuthenticatePlain(object sender, AUTH_e_Authenticate e)
            {
                e.IsAuthenticated = !SecureConnectionMissing() && AuthenticateAccount(e.UserName, e.Password);
            }

            private void Session_AuthenticateToken(object sender, AUTH_e_Authenticate e)
            {
                this.identity = null;
                if (SecureConnectionMissing())
                {
                    e.IsAuthenticated = false;
                    return;
                }

                try
                {
                    using (var scope = this.serviceScopeFactory.CreateScope())
                    {
                        var tokens = scope.ServiceProvider.GetRequiredService<IApiTokenService>();
                        var (outcome, loggedIn) = MailAuthenticator.LoginWithTokenAsync(tokens, e.UserName, e.Password, MailProtocol.Imap)
                            .GetAwaiter().GetResult();
                        if (outcome == MailLoginOutcome.Failed)
                        {
                            log.Warning("IMAP OAuth2 authentication failed. RemoteEndpoint: {remoteEndpoint}", session.RemoteEndPoint);
                            e.IsAuthenticated = false;
                            return;
                        }

                        this.identity = loggedIn;
                        e.IsAuthenticated = true;
                    }
                }
                catch (Exception ex)
                {
                    log.Error(ex, "IMAP OAuth2 authentication error. RemoteEndpoint: {remoteEndpoint}", session.RemoteEndPoint);
                    e.IsAuthenticated = false;
                }
            }

            private void Session_Login(object sender, IMAP_e_Login e)
            {
                if (SecureConnectionMissing())
                {
                    // RFC 5530: tells the person that the password is not the problem.
                    e.FailureText = "[PRIVACYREQUIRED] A secure connection is required, use STARTTLS first.";
                    return;
                }

                e.IsAuthenticated = AuthenticateAccount(e.UserName, e.Password);
            }

            private bool AuthenticateAccount(string userName, string password)
            {
                // Etap 8 (ADR-025): zawsze konto z bazy (hasher i blokada jak w Web); AuthenticationRequired i hasła
                // z ServerOptions.Users nie dotyczą IMAP. Anonimowo tylko przy jawnym ImapAllowAnonymous.
                this.identity = null;
                try
                {
                    using (var scope = this.serviceScopeFactory.CreateScope())
                    {
                        var accountService = scope.ServiceProvider.GetRequiredService<IAccountService>();
                        var dbContext = scope.ServiceProvider.GetRequiredService<IMessagesRepository>().DbContext;
                        var (outcome, loggedIn) = MailAuthenticator.LoginAsync(accountService, dbContext, userName, password,
                            this.serverOptions.CurrentValue, MailProtocol.Imap, Huherko.FakeSmtp.Server.Audit.AuditLog.FormatIp(session.RemoteEndPoint)).GetAwaiter().GetResult();

                        if (outcome == MailLoginOutcome.Failed)
                        {
                            log.Warning("IMAP authentication failed. RemoteEndpoint: {remoteEndpoint}", session.RemoteEndPoint);
                            return false;
                        }

                        this.identity = loggedIn;
                        log.Information("IMAP authentication successful. Account: {userId}, Anonymous: {anonymous}, RemoteEndpoint: {remoteEndpoint}",
                            loggedIn.UserId, loggedIn.IsAnonymous, session.RemoteEndPoint);
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    log.Error(ex, "IMAP authentication error. RemoteEndpoint: {remoteEndpoint}", session.RemoteEndPoint);
                    return false;
                }
            }

            private void Session_List(object sender, IMAP_e_List e)
            {
                foreach (var folder in GetMatchingFolders(e.FolderReferenceName, e.FolderFilter))
                {
                    e.Folders.Add(new IMAP_r_u_List(folder.Name, ImapFolderNames.Delimiter, folder.Attributes));
                }
            }

            private void Session_LSub(object sender, IMAP_e_LSub e)
            {
                // Subscriptions are not tracked, so all folders are treated as subscribed
                foreach (var folder in GetMatchingFolders(e.FolderReferenceName, e.FolderFilter))
                {
                    e.Folders.Add(new IMAP_r_u_LSub(folder.Name, ImapFolderNames.Delimiter, folder.Attributes));
                }
            }
        }
    }
}
