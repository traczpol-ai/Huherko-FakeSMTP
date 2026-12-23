using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>System folder of the user in the style of Exchange Online; Custom = own folder.</summary>
    public enum UserFolderKind
    {
        Custom = 0,
        Inbox = 1,
        Drafts = 2,
        Sent = 3,
        Deleted = 4,
        Junk = 5,
        Archive = 6,
    }

    /// <summary>
    /// Mail folder of one user. The structure belongs to the user: messages are not copied, and moving a message
    /// changes nothing for the others.
    /// </summary>
    public class UserFolder
    {
        public Guid Id { get; set; }

        public Guid UserId { get; set; }
        public AppUser User { get; set; }

        public Guid? ParentId { get; set; }
        public UserFolder Parent { get; set; }

        public string Name { get; set; }

        /// <summary>Name after NormalizeName; unique among the folders of one level (checked by the service).</summary>
        public string NormalizedName { get; set; }

        public UserFolderKind Kind { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public static string NormalizeName(string name) => name?.Trim().ToUpperInvariant();
    }

    /// <summary>
    /// State of a message for one user: read, important, categories and removed from the view. No row = initial state:
    /// read according to IsUnread, no flags.
    /// </summary>
    public class UserMessageState
    {
        public Guid UserId { get; set; }
        public AppUser User { get; set; }

        public Guid MessageId { get; set; }
        public Message Message { get; set; }

        /// <summary>null = no own state (the initial state of the message applies).</summary>
        public bool? IsRead { get; set; }

        public bool IsImportant { get; set; }

        /// <summary>Categories separated by commas (no commas in the names), up to 500 characters.</summary>
        public string Categories { get; set; }

        /// <summary>Second deletion: the message disappears from the view of this user, the others keep it.</summary>
        public bool IsRemoved { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Place of a message in a folder of a user. No row for a pair (user, message) means the default folder: Sent Items
    /// for messages of the folder Sent, otherwise Inbox. Copying adds a row, moving replaces all rows of the user for
    /// the message.
    /// </summary>
    public class UserMessageFolder
    {
        public Guid UserId { get; set; }

        public Guid MessageId { get; set; }
        public Message Message { get; set; }

        public Guid FolderId { get; set; }
        public UserFolder Folder { get; set; }

        public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    }
}
