using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Explicit access to one message, independent of the access rules: for a user (UserId) or a user group
    /// (UserGroupId), exactly one of the two. Given when an .eml/.msg file is imported; it decides who sees the message
    /// and changes no folders or states.
    /// </summary>
    public class MessageAccessGrant
    {
        public long Id { get; set; }

        public Guid MessageId { get; set; }
        public Message Message { get; set; }

        public Guid? UserId { get; set; }
        public AppUser User { get; set; }

        public long? UserGroupId { get; set; }
        public UserGroup UserGroup { get; set; }

        public Guid? GrantedByUserId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
