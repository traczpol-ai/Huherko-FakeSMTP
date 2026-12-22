using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Mail
{
    public sealed class UserFolderView
    {
        public Guid Id { get; init; }
        public Guid? ParentId { get; init; }
        public string Name { get; init; }

        /// <summary>Ścieżka z separatorem <c>/</c> (np. <c>Projekty/Alfa</c>); to jej używa <c>folderName</c> w API.</summary>
        public string Path { get; init; }
        public string Kind { get; init; }
        public int Depth { get; init; }
        public bool IsSystem => Kind != nameof(UserFolderKind.Custom);
    }

    public enum MailFolderOutcome
    {
        Succeeded,
        Invalid,
        NotFound,
        Conflict,
    }

    public sealed class MailFolderResult
    {
        public MailFolderOutcome Outcome { get; init; }
        public string[] Errors { get; init; } = Array.Empty<string>();
        public UserFolderView Folder { get; init; }
        public bool Succeeded => Outcome == MailFolderOutcome.Succeeded;
    }

    public sealed class MailBulkResult
    {
        public List<Guid> Updated { get; } = new List<Guid>();

        /// <summary>Wiadomości spoza zakresu albo nieistniejące (nie da się ich odróżnić, ADR-005).</summary>
        public List<Guid> NotFound { get; } = new List<Guid>();

        /// <summary>Wiadomości usunięte z indywidualnego widoku (drugie usunięcie).</summary>
        public List<Guid> Removed { get; } = new List<Guid>();
    }

    /// <summary>
    /// ADR-058: indywidualne foldery pocztowe w stylu Exchange Online. Wszystkie operacje dotyczą wyłącznie widoku
    /// wskazanego użytkownika i nie tworzą kopii wiadomości.
    /// </summary>
    public interface IUserFolderService
    {
        Task<IReadOnlyList<UserFolderView>> ListAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Folder po ścieżce (<c>Projekty/Alfa</c>) albo dawnej nazwie (<c>INBOX</c>, <c>Sent</c>); <c>null</c>, gdy go nie ma.</summary>
        Task<UserFolder> ResolveAsync(Guid userId, string pathOrAlias, CancellationToken cancellationToken = default);

        Task<MailFolderResult> CreateAsync(Guid userId, Guid? parentId, string name, CancellationToken cancellationToken = default);

        Task<MailFolderResult> UpdateAsync(Guid userId, Guid folderId, string newName, Guid? newParentId, bool parentSpecified, CancellationToken cancellationToken = default);

        Task<MailFolderResult> DeleteAsync(Guid userId, Guid folderId, CancellationToken cancellationToken = default);

        /// <summary>Przenosi (<paramref name="copy"/> = false) albo kopiuje wiadomości z zakresu principala do folderu jego użytkownika.</summary>
        Task<(MailFolderOutcome Outcome, MailBulkResult Result)> MoveAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> messageIds, Guid folderId, bool copy,
            CancellationToken cancellationToken = default);

        /// <summary>Ustawia (albo zdejmuje) flagę „ważna” tylko w widoku użytkownika.</summary>
        Task<MailBulkResult> SetImportantAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> messageIds, bool important, CancellationToken cancellationToken = default);

        /// <summary>Indywidualne usunięcie: pierwsze przenosi do Elementów usuniętych, drugie usuwa z widoku użytkownika.</summary>
        Task<MailBulkResult> TrashAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc />
    public sealed class UserFolderService : IUserFolderService
    {
        public const int MaxDepth = 8;
        public const int MaxFoldersPerUser = 500;
        public const int MaxBulk = 1000;

        private static SemaphoreSlim WriteLock => UserFolderResolver.WriteLock;

        private static (UserFolderKind Kind, string Name)[] SystemFolders => UserFolderResolver.SystemFolders;

        private readonly FakeSmtpDbContext dbContext;
        private readonly IMessageAccessService accessService;

        public UserFolderService(FakeSmtpDbContext dbContext, IMessageAccessService accessService)
        {
            this.dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            this.accessService = accessService ?? throw new ArgumentNullException(nameof(accessService));
        }

        private async Task<List<UserFolder>> LoadFoldersAsync(Guid userId, CancellationToken cancellationToken)
        {
            List<UserFolder> folders = await dbContext.UserFolders.Where(f => f.UserId == userId).ToListAsync(cancellationToken);
            var missing = SystemFolders.Where(s => folders.All(f => f.Kind != s.Kind)).ToList();
            if (missing.Count == 0)
            {
                return folders;
            }

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                folders = await dbContext.UserFolders.Where(f => f.UserId == userId).ToListAsync(cancellationToken);
                foreach (var (kind, name) in SystemFolders.Where(s => folders.All(f => f.Kind != s.Kind)))
                {
                    var folder = new UserFolder { Id = Guid.NewGuid(), UserId = userId, Name = name, NormalizedName = UserFolder.NormalizeName(name), Kind = kind };
                    dbContext.UserFolders.Add(folder);
                    folders.Add(folder);
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                return folders;
            }
            finally
            {
                WriteLock.Release();
            }
        }

        private static List<UserFolderView> ToViews(List<UserFolder> folders)
        {
            var byParent = folders.ToLookup(f => f.ParentId);
            var result = new List<UserFolderView>();

            void Visit(UserFolder f, string parentPath, int depth)
            {
                string path = parentPath == null ? f.Name : parentPath + "/" + f.Name;
                result.Add(new UserFolderView { Id = f.Id, ParentId = f.ParentId, Name = f.Name, Path = path, Kind = f.Kind.ToString(), Depth = depth });
                foreach (UserFolder child in byParent[f.Id].OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Visit(child, path, depth + 1);
                }
            }

            IEnumerable<UserFolder> roots = byParent[null]
                .OrderBy(f => f.Kind == UserFolderKind.Custom ? 1 : 0)
                .ThenBy(f => f.Kind == UserFolderKind.Custom ? 0 : (int)f.Kind)
                .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase);
            foreach (UserFolder root in roots)
            {
                Visit(root, null, 0);
            }

            return result;
        }

        public async Task<IReadOnlyList<UserFolderView>> ListAsync(Guid userId, CancellationToken cancellationToken = default) =>
            ToViews(await LoadFoldersAsync(userId, cancellationToken));

        public async Task<UserFolder> ResolveAsync(Guid userId, string pathOrAlias, CancellationToken cancellationToken = default)
        {
            List<UserFolder> folders = await LoadFoldersAsync(userId, cancellationToken);
            if (string.IsNullOrWhiteSpace(pathOrAlias))
            {
                return folders.First(f => f.Kind == UserFolderKind.Inbox);
            }

            return UserFolderResolver.Resolve(folders, pathOrAlias);
        }

        private static string ValidateName(string name, out string normalized)
        {
            string trimmed = name?.Trim();
            normalized = UserFolder.NormalizeName(trimmed);
            if (string.IsNullOrEmpty(trimmed))
            {
                return "Folder name is required.";
            }

            if (trimmed.Length > UserMailStateModelConfiguration.FolderNameMaxLength)
            {
                return $"Folder name can have at most {UserMailStateModelConfiguration.FolderNameMaxLength} characters.";
            }

            if (trimmed.Any(c => char.IsControl(c) || c == '/' || c == '\\'))
            {
                return "Folder name cannot contain slashes or control characters.";
            }

            if (trimmed.All(c => c == '.'))
            {
                // S11-004: "." and ".." are path elements outside this application (exported archives, mail clients).
                return "Folder name cannot consist of dots only.";
            }

            return null;
        }

        private static int DepthOf(List<UserFolder> folders, UserFolder folder)
        {
            int depth = 0;
            for (UserFolder f = folder; f?.ParentId != null && depth <= MaxDepth + 1; depth++)
            {
                Guid parent = f.ParentId.Value;
                f = folders.FirstOrDefault(x => x.Id == parent);
            }

            return depth;
        }

        private static MailFolderResult Fail(MailFolderOutcome outcome, string message) =>
            new MailFolderResult { Outcome = outcome, Errors = new[] { message } };

        public async Task<MailFolderResult> CreateAsync(Guid userId, Guid? parentId, string name, CancellationToken cancellationToken = default)
        {
            string error = ValidateName(name, out string normalized);
            if (error != null)
            {
                return Fail(MailFolderOutcome.Invalid, error);
            }

            List<UserFolder> folders = await LoadFoldersAsync(userId, cancellationToken);
            UserFolder parent = null;
            if (parentId != null)
            {
                parent = folders.FirstOrDefault(f => f.Id == parentId);
                if (parent == null)
                {
                    return Fail(MailFolderOutcome.NotFound, "Parent folder does not exist.");
                }

                if (DepthOf(folders, parent) + 1 >= MaxDepth)
                {
                    return Fail(MailFolderOutcome.Invalid, $"Folders can be nested at most {MaxDepth} levels deep.");
                }
            }

            if (folders.Count >= MaxFoldersPerUser)
            {
                return Fail(MailFolderOutcome.Invalid, $"At most {MaxFoldersPerUser} folders per user.");
            }

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                if (await dbContext.UserFolders.AnyAsync(f => f.UserId == userId && f.ParentId == parentId && f.NormalizedName == normalized, cancellationToken))
                {
                    return Fail(MailFolderOutcome.Conflict, "A folder with this name already exists here.");
                }

                var folder = new UserFolder { Id = Guid.NewGuid(), UserId = userId, ParentId = parentId, Name = name.Trim(), NormalizedName = normalized, Kind = UserFolderKind.Custom };
                dbContext.UserFolders.Add(folder);
                await dbContext.SaveChangesAsync(cancellationToken);
                folders.Add(folder);
                return new MailFolderResult { Outcome = MailFolderOutcome.Succeeded, Folder = ToViews(folders).Single(v => v.Id == folder.Id) };
            }
            finally
            {
                WriteLock.Release();
            }
        }

        public async Task<MailFolderResult> UpdateAsync(Guid userId, Guid folderId, string newName, Guid? newParentId, bool parentSpecified,
            CancellationToken cancellationToken = default)
        {
            List<UserFolder> folders = await LoadFoldersAsync(userId, cancellationToken);
            UserFolder folder = folders.FirstOrDefault(f => f.Id == folderId);
            if (folder == null)
            {
                return Fail(MailFolderOutcome.NotFound, "Folder does not exist.");
            }

            if (folder.Kind != UserFolderKind.Custom)
            {
                return Fail(MailFolderOutcome.Invalid, "System folders cannot be renamed or moved.");
            }

            string name = newName ?? folder.Name;
            string error = ValidateName(name, out string normalized);
            if (error != null)
            {
                return Fail(MailFolderOutcome.Invalid, error);
            }

            Guid? parentId = parentSpecified ? newParentId : folder.ParentId;
            if (parentId != null)
            {
                UserFolder parent = folders.FirstOrDefault(f => f.Id == parentId);
                if (parent == null)
                {
                    return Fail(MailFolderOutcome.NotFound, "Parent folder does not exist.");
                }

                for (UserFolder cursor = parent; cursor != null; cursor = cursor.ParentId == null ? null : folders.FirstOrDefault(f => f.Id == cursor.ParentId))
                {
                    if (cursor.Id == folder.Id)
                    {
                        return Fail(MailFolderOutcome.Invalid, "A folder cannot be moved into itself or its own subfolder.");
                    }
                }

                if (DepthOf(folders, parent) + 1 + SubtreeHeight(folders, folder) >= MaxDepth)
                {
                    return Fail(MailFolderOutcome.Invalid, $"Folders can be nested at most {MaxDepth} levels deep.");
                }
            }

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                if (await dbContext.UserFolders.AnyAsync(f => f.UserId == userId && f.Id != folderId && f.ParentId == parentId && f.NormalizedName == normalized, cancellationToken))
                {
                    return Fail(MailFolderOutcome.Conflict, "A folder with this name already exists here.");
                }

                UserFolder tracked = await dbContext.UserFolders.SingleAsync(f => f.Id == folderId, cancellationToken);
                tracked.Name = name.Trim();
                tracked.NormalizedName = normalized;
                tracked.ParentId = parentId;
                await dbContext.SaveChangesAsync(cancellationToken);
                folder.Name = tracked.Name;
                folder.NormalizedName = normalized;
                folder.ParentId = parentId;
                return new MailFolderResult { Outcome = MailFolderOutcome.Succeeded, Folder = ToViews(folders).Single(v => v.Id == folderId) };
            }
            finally
            {
                WriteLock.Release();
            }
        }

        private static int SubtreeHeight(List<UserFolder> folders, UserFolder folder) =>
            folders.Where(f => f.ParentId == folder.Id).Select(c => 1 + SubtreeHeight(folders, c)).DefaultIfEmpty(0).Max();

        public async Task<MailFolderResult> DeleteAsync(Guid userId, Guid folderId, CancellationToken cancellationToken = default)
        {
            List<UserFolder> folders = await LoadFoldersAsync(userId, cancellationToken);
            UserFolder folder = folders.FirstOrDefault(f => f.Id == folderId);
            if (folder == null)
            {
                return Fail(MailFolderOutcome.NotFound, "Folder does not exist.");
            }

            if (folder.Kind != UserFolderKind.Custom)
            {
                return Fail(MailFolderOutcome.Invalid, "System folders cannot be deleted.");
            }

            var subtree = new List<Guid>();
            void Collect(Guid id)
            {
                subtree.Add(id);
                foreach (UserFolder child in folders.Where(f => f.ParentId == id))
                {
                    Collect(child.Id);
                }
            }

            Collect(folderId);
            Guid deletedId = folders.First(f => f.Kind == UserFolderKind.Deleted).Id;

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
                List<UserMessageFolder> links = await dbContext.UserMessageFolders
                    .Where(l => l.UserId == userId && subtree.Contains(l.FolderId)).ToListAsync(cancellationToken);
                var affected = links.Select(l => l.MessageId).Distinct().ToList();
                dbContext.UserMessageFolders.RemoveRange(links);
                await dbContext.SaveChangesAsync(cancellationToken);

                // Wiadomości, które straciły ostatnie umieszczenie, trafiają do Elementów usuniętych (nie wracają po cichu do Odebranych).
                var stillPlaced = (await dbContext.UserMessageFolders.Where(l => l.UserId == userId && affected.Contains(l.MessageId))
                    .Select(l => l.MessageId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
                foreach (Guid messageId in affected.Where(id => !stillPlaced.Contains(id)))
                {
                    dbContext.UserMessageFolders.Add(new UserMessageFolder { UserId = userId, MessageId = messageId, FolderId = deletedId });
                }

                dbContext.UserFolders.RemoveRange(await dbContext.UserFolders.Where(f => subtree.Contains(f.Id)).ToListAsync(cancellationToken));
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new MailFolderResult { Outcome = MailFolderOutcome.Succeeded };
            }
            finally
            {
                WriteLock.Release();
            }
        }

        private async Task<List<Message>> ScopedMessagesAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            var distinct = ids.Distinct().ToList();
            Guid uid = principal.UserId.Value;
            return await accessService.ApplyScope(dbContext.Messages, principal)
                .Where(m => distinct.Contains(m.Id)).Include(m => m.UserFolderLinks.Where(l => l.UserId == uid)).Include(m => m.MailboxFolder)
                .ToListAsync(cancellationToken);
        }

        public async Task<(MailFolderOutcome Outcome, MailBulkResult Result)> MoveAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> messageIds, Guid folderId, bool copy,
            CancellationToken cancellationToken = default)
        {
            var result = new MailBulkResult();
            if (principal?.UserId == null || messageIds == null || messageIds.Count > MaxBulk)
            {
                return (MailFolderOutcome.Invalid, result);
            }

            Guid userId = principal.UserId.Value;
            List<UserFolder> folders = await LoadFoldersAsync(userId, cancellationToken);
            UserFolder target = folders.FirstOrDefault(f => f.Id == folderId);
            if (target == null)
            {
                return (MailFolderOutcome.NotFound, result);
            }

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                List<Message> messages = await ScopedMessagesAsync(principal, messageIds, cancellationToken);
                foreach (Message message in messages)
                {
                    var own = message.UserFolderLinks.Where(l => l.UserId == userId).ToList();
                    if (copy)
                    {
                        if (own.All(l => l.FolderId != folderId))
                        {
                            // Kopia bez własnych wierszy musi zachować dotychczasowe (domyślne) umieszczenie.
                            if (own.Count == 0)
                            {
                                UserFolder current = DefaultFolder(folders, message);
                                if (current != null && current.Id != folderId)
                                {
                                    dbContext.UserMessageFolders.Add(new UserMessageFolder { UserId = userId, MessageId = message.Id, FolderId = current.Id });
                                }
                            }

                            dbContext.UserMessageFolders.Add(new UserMessageFolder { UserId = userId, MessageId = message.Id, FolderId = folderId });
                        }
                    }
                    else
                    {
                        dbContext.UserMessageFolders.RemoveRange(own.Where(l => l.FolderId != folderId));
                        if (own.All(l => l.FolderId != folderId))
                        {
                            dbContext.UserMessageFolders.Add(new UserMessageFolder { UserId = userId, MessageId = message.Id, FolderId = folderId });
                        }
                    }

                    result.Updated.Add(message.Id);
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                var found = messages.Select(m => m.Id).ToHashSet();
                result.NotFound.AddRange(messageIds.Distinct().Where(id => !found.Contains(id)));
                return (MailFolderOutcome.Succeeded, result);
            }
            finally
            {
                WriteLock.Release();
            }
        }

        /// <summary>Folder domyślny wiadomości (bez własnych umieszczeń): Elementy wysłane dla folderu Sent, w pozostałych przypadkach Odebrane.</summary>
        private static UserFolder DefaultFolder(List<UserFolder> folders, Message message) =>
            message.MailboxFolder?.Name == MailboxFolder.SENT
                ? folders.FirstOrDefault(f => f.Kind == UserFolderKind.Sent)
                : folders.FirstOrDefault(f => f.Kind == UserFolderKind.Inbox);

        public async Task<MailBulkResult> TrashAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken = default)
        {
            var result = new MailBulkResult();
            if (principal?.UserId == null || messageIds == null || messageIds.Count > MaxBulk)
            {
                return result;
            }

            Guid userId = principal.UserId.Value;
            List<UserFolder> folders = await LoadFoldersAsync(userId, cancellationToken);
            Guid deletedId = folders.First(f => f.Kind == UserFolderKind.Deleted).Id;

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                List<Message> messages = await ScopedMessagesAsync(principal, messageIds, cancellationToken);
                var ids = messages.Select(m => m.Id).ToList();
                var states = await dbContext.UserMessageStates.Where(s => s.UserId == userId && ids.Contains(s.MessageId)).ToDictionaryAsync(s => s.MessageId, cancellationToken);
                foreach (Message message in messages)
                {
                    var own = message.UserFolderLinks.Where(l => l.UserId == userId).ToList();
                    if (own.Any(l => l.FolderId == deletedId))
                    {
                        dbContext.UserMessageFolders.RemoveRange(own);
                        if (states.TryGetValue(message.Id, out UserMessageState state))
                        {
                            state.IsRemoved = true;
                            state.UpdatedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            dbContext.UserMessageStates.Add(new UserMessageState { UserId = userId, MessageId = message.Id, IsRemoved = true });
                        }

                        result.Removed.Add(message.Id);
                    }
                    else
                    {
                        dbContext.UserMessageFolders.RemoveRange(own);
                        dbContext.UserMessageFolders.Add(new UserMessageFolder { UserId = userId, MessageId = message.Id, FolderId = deletedId });
                    }

                    result.Updated.Add(message.Id);
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                var found = ids.ToHashSet();
                result.NotFound.AddRange(messageIds.Distinct().Where(id => !found.Contains(id)));
                return result;
            }
            finally
            {
                WriteLock.Release();
            }
        }

        public async Task<MailBulkResult> SetImportantAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> messageIds, bool important, CancellationToken cancellationToken = default)
        {
            var result = new MailBulkResult();
            if (principal?.UserId == null || messageIds == null || messageIds.Count > MaxBulk)
            {
                return result;
            }

            Guid userId = principal.UserId.Value;
            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                var distinct = messageIds.Distinct().ToList();
                var visible = await accessService.ApplyScope(dbContext.Messages, principal).Where(m => distinct.Contains(m.Id)).Select(m => m.Id).ToListAsync(cancellationToken);
                var states = await dbContext.UserMessageStates.Where(s => s.UserId == userId && visible.Contains(s.MessageId)).ToDictionaryAsync(s => s.MessageId, cancellationToken);
                foreach (Guid id in visible)
                {
                    if (states.TryGetValue(id, out UserMessageState state))
                    {
                        state.IsImportant = important;
                        state.UpdatedAt = DateTime.UtcNow;
                    }
                    else if (important)
                    {
                        dbContext.UserMessageStates.Add(new UserMessageState { UserId = userId, MessageId = id, IsImportant = true });
                    }

                    result.Updated.Add(id);
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                result.NotFound.AddRange(distinct.Where(id => !visible.Contains(id)));
                return result;
            }
            finally
            {
                WriteLock.Release();
            }
        }
    }
}
