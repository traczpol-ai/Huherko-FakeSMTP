using System;
using System.Collections.Generic;
using System.Linq;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Mail
{
    /// <summary>
    /// ADR-058/059: synchroniczny dostęp do folderów użytkownika dla IMAP i POP3 (zdarzenia biblioteki serwera są synchroniczne)
    /// oraz wspólne funkcje ścieżek i nazw. Zapisy używają tej samej blokady co <see cref="UserFolderService"/>.
    /// </summary>
    public static class UserFolderResolver
    {
        internal static readonly System.Threading.SemaphoreSlim WriteLock = new(1, 1);

        internal static readonly (UserFolderKind Kind, string Name)[] SystemFolders =
        {
            (UserFolderKind.Inbox, "Inbox"),
            (UserFolderKind.Drafts, "Drafts"),
            (UserFolderKind.Sent, "Sent Items"),
            (UserFolderKind.Deleted, "Deleted Items"),
            (UserFolderKind.Junk, "Junk Email"),
            (UserFolderKind.Archive, "Archive"),
        };

        /// <summary>Foldery użytkownika; brakujące foldery systemowe są tworzone.</summary>
        public static List<UserFolder> LoadEnsured(FakeSmtpDbContext dbContext, Guid userId)
        {
            List<UserFolder> folders = dbContext.UserFolders.Where(f => f.UserId == userId).ToList();
            if (SystemFolders.All(s => folders.Any(f => f.Kind == s.Kind)))
            {
                return folders;
            }

            WriteLock.Wait();
            try
            {
                folders = dbContext.UserFolders.Where(f => f.UserId == userId).ToList();
                foreach (var (kind, name) in SystemFolders.Where(s => folders.All(f => f.Kind != s.Kind)))
                {
                    var folder = new UserFolder { Id = Guid.NewGuid(), UserId = userId, Name = name, NormalizedName = UserFolder.NormalizeName(name), Kind = kind };
                    dbContext.UserFolders.Add(folder);
                    folders.Add(folder);
                }

                dbContext.SaveChanges();
                return folders;
            }
            finally
            {
                WriteLock.Release();
            }
        }

        /// <summary>Foldery w kolejności drzewa z pełnymi ścieżkami (<c>Projekty/Alfa</c>).</summary>
        public static List<(string Path, UserFolder Folder)> Paths(IReadOnlyCollection<UserFolder> all)
        {
            var result = new List<(string, UserFolder)>();
            void Visit(UserFolder f, string parent)
            {
                string path = parent == null ? f.Name : parent + "/" + f.Name;
                result.Add((path, f));
                foreach (UserFolder child in all.Where(c => c.ParentId == f.Id).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Visit(child, path);
                }
            }

            foreach (UserFolder root in all.Where(f => f.ParentId == null)
                         .OrderBy(f => f.Kind == UserFolderKind.Custom ? 1 : 0).ThenBy(f => f.Kind == UserFolderKind.Custom ? 0 : (int)f.Kind)
                         .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Visit(root, null);
            }

            return result;
        }

        /// <summary>Folder po ścieżce albo dawnej nazwie (<c>INBOX</c>, <c>Sent</c>, bez rozróżniania wielkości liter); <c>null</c>, gdy go nie ma.</summary>
        public static UserFolder Resolve(IReadOnlyCollection<UserFolder> folders, string pathOrAlias)
        {
            if (string.IsNullOrWhiteSpace(pathOrAlias) || string.Equals(pathOrAlias.Trim(), "INBOX", StringComparison.OrdinalIgnoreCase))
            {
                return folders.FirstOrDefault(f => f.Kind == UserFolderKind.Inbox);
            }

            if (string.Equals(pathOrAlias.Trim(), "Sent", StringComparison.OrdinalIgnoreCase))
            {
                return folders.FirstOrDefault(f => f.Kind == UserFolderKind.Sent);
            }

            UserFolder current = null;
            foreach (string part in pathOrAlias.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string normalized = UserFolder.NormalizeName(part);
                Guid? parentId = current?.Id;
                current = folders.FirstOrDefault(f => f.ParentId == parentId && f.NormalizedName == normalized);
                if (current == null)
                {
                    return null;
                }
            }

            return current;
        }

        /// <summary>Nazwa folderu w IMAP: skrzynka odbiorcza zawsze jako <c>INBOX</c> (RFC 3501), pozostałe jako ścieżka.</summary>
        public static string ImapName(UserFolder folder, string path) => folder.Kind == UserFolderKind.Inbox ? "INBOX" : path;

        /// <summary>Atrybuty „special-use” (RFC 6154) dla folderów systemowych.</summary>
        public static string[] SpecialUse(UserFolderKind kind) => kind switch
        {
            UserFolderKind.Drafts => new[] { "\\Drafts" },
            UserFolderKind.Sent => new[] { "\\Sent" },
            UserFolderKind.Deleted => new[] { "\\Trash" },
            UserFolderKind.Junk => new[] { "\\Junk" },
            UserFolderKind.Archive => new[] { "\\Archive" },
            _ => Array.Empty<string>(),
        };
    }
}
