using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// User of the application, stored in the database. The password only as a hash (IAppPasswordHasher), never as
    /// plain text.
    /// </summary>
    public class AppUser
    {
        [Key]
        public Guid Id { get; set; } = Guid.NewGuid();

        [Required, MaxLength(256)]
        public string UserName { get; set; }

        /// <summary>Login after NormalizeUserName; unique index.</summary>
        [Required, MaxLength(256)]
        public string NormalizedUserName { get; set; }

        [MaxLength(256)]
        public string DisplayName { get; set; }

        /// <summary>
        /// Hash in the format of ASP.NET Core Identity v3 (PBKDF2). Null = no password, sign-in impossible.
        /// </summary>
        [MaxLength(512)]
        public string PasswordHash { get; set; }

        public int RoleId { get; set; } = Role.UserId;

        public virtual Role Role { get; set; }

        public bool IsEnabled { get; set; } = true;

        public bool MustChangePassword { get; set; }

        /// <summary>
        /// the administrator requires a passkey (WebAuthn) as the second factor of the password sign-in to the panel.
        /// Only for local accounts with the role User; ignored for an administrator (PasskeyEnforced).
        /// </summary>
        public bool PasskeyRequired { get; set; }

        /// <summary>the global passkey requirement is on (not stored; loaded with the account).</summary>
        [NotMapped]
        public bool GlobalPasskeyRequired { get; set; }

        /// <summary>
        /// Effective passkey requirement: flag of the account or global, local account (with a password) and not an
        /// administrator.
        /// </summary>
        [NotMapped]
        public bool PasskeyEnforced => (PasskeyRequired || GlobalPasskeyRequired) && !IsAdministrator && !string.IsNullOrEmpty(PasswordHash);

        /// <summary>Number of registered passkeys (not stored; loaded by PasskeyService).</summary>
        [NotMapped]
        public int PasskeyCount { get; set; }

        /// <summary>Changed with every change of the password or permissions; ends the sessions.</summary>
        [Required, MaxLength(64)]
        public string SecurityStamp { get; set; } = NewSecurityStamp();

        /// <summary>
        /// Permission given by an administrator: marking the visible messages as read/unread. Off by default.
        /// </summary>
        public bool CanMarkMessagesRead { get; set; }

        /// <summary>Permission given by an administrator: deleting the visible messages. Off by default.</summary>
        public bool CanDeleteMessages { get; set; }

        /// <summary>
        /// Permission given by an administrator: all envelope recipients (also Bcc and people to whom the message was
        /// delivered) are visible in the list, view and search. Off by default: a User sees only the addresses of the
        /// To/Cc headers and the own addresses from RECIPIENT_EMAIL rules.
        /// </summary>
        public bool CanViewAllRecipients { get; set; }

        /// <summary>
        /// mailbox (name from Settings &gt; Mailboxes) for mail sent with SMTP AUTH by this account, when "Deliver
        /// messages to sending user's default mailbox" is on. Null or "Default" = default mailbox. Replaces
        /// DefaultMailbox of the old list ServerOptions.Users.
        /// </summary>
        [MaxLength(256)]
        public string DefaultMailbox { get; set; }

        /// <summary>
        /// export formats (ExportFormats flags) granted to the account. EML and MSG by default, as before the export
        /// permissions existed, so earlier downloads still work.
        /// </summary>
        public int ExportFormats { get; set; } = 3;

        /// <summary>
        /// permissions from the groups of the user (not stored; loaded with the account by UserGroupPermissions).
        /// </summary>
        [NotMapped]
        public GroupGrants GroupGrants { get; set; }

        /// <summary>Effective permission: the account or any enabled group.</summary>
        public bool EffectiveCanMarkMessagesRead => CanMarkMessagesRead || GroupGrants.CanMarkMessagesRead;

        public bool EffectiveCanDeleteMessages => CanDeleteMessages || GroupGrants.CanDeleteMessages;

        public bool EffectiveCanViewAllRecipients => CanViewAllRecipients || GroupGrants.CanViewAllRecipients;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        public DateTime? LastLoginAt { get; set; }

        public int FailedLoginCount { get; set; }

        public DateTime? LockoutEnd { get; set; }

        public virtual ICollection<ApiToken> ApiTokens { get; set; } = new List<ApiToken>();

        public bool IsAdministrator => RoleId == Role.AdministratorId;

        public static string NormalizeUserName(string userName)
        {
            return userName?.Trim().ToUpperInvariant();
        }

        public static string NewSecurityStamp()
        {
            return Guid.NewGuid().ToString("N");
        }
    }

    /// <summary>Permissions that the user gets from the (enabled) groups.</summary>
    public readonly record struct GroupGrants(bool CanMarkMessagesRead, bool CanDeleteMessages, bool CanViewAllRecipients);
}
