using System;
using System.ComponentModel.DataAnnotations;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// API token for automation. The token acts for the user and has the same role, permissions and access rules. Only
    /// the SHA-256 hash of the token is stored, never the token itself.
    /// </summary>
    public class ApiToken
    {
        [Key]
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid UserId { get; set; }

        public virtual AppUser User { get; set; }

        [Required, MaxLength(128)]
        public string Name { get; set; }

        /// <summary>Visible prefix of the token (to find and recognise it), e.g. the first 8 characters.</summary>
        [Required, MaxLength(16)]
        public string TokenPrefix { get; set; }

        /// <summary>
        /// hint for the administrator, the first three and the last three characters of the token (e.g. fak…x9Q),
        /// stored when it is created. Null for older tokens. Not enough to rebuild the token.
        /// </summary>
        [MaxLength(16)]
        public string Hint { get; set; }

        /// <summary>SHA-256 of the whole token, hex.</summary>
        [Required, MaxLength(128)]
        public string TokenHash { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? ExpiresAt { get; set; }

        public DateTime? LastUsedAt { get; set; }

        public DateTime? RevokedAt { get; set; }
    }
}
