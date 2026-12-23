using System;
using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// User group. A group grants its members the same permissions as the flags of an account (CanMarkMessagesRead
    /// etc.). The effective permissions of a user are those of the account plus those of all enabled groups; a disabled
    /// group grants nothing.
    /// </summary>
    public class UserGroup
    {
        public long Id { get; set; }

        public string Name { get; set; }

        /// <summary>Name after NormalizeName; unique index.</summary>
        public string NormalizedName { get; set; }

        public string Description { get; set; }

        public bool IsEnabled { get; set; } = true;

        public bool CanMarkMessagesRead { get; set; }

        public bool CanDeleteMessages { get; set; }

        public bool CanViewAllRecipients { get; set; }

        /// <summary>
        /// export formats granted to the members of the group (ExportFormats flags); a disabled group grants nothing.
        /// </summary>
        public int ExportFormats { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        public List<UserGroupMember> Members { get; set; } = new List<UserGroupMember>();

        public static string NormalizeName(string name) => name?.Trim().ToUpperInvariant();
    }

    /// <summary>Membership of a user in a group (a user can be in several groups).</summary>
    public class UserGroupMember
    {
        public long GroupId { get; set; }

        public UserGroup Group { get; set; }

        public Guid UserId { get; set; }

        public AppUser User { get; set; }

        public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    }
}
