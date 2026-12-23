using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Role of a user. System roles are created by the migration and have fixed identifiers, so the code can refer to
    /// them without queries.
    /// </summary>
    public class Role
    {
        public const int AdministratorId = 1;
        public const int UserId = 2;

        public const string AdministratorName = "Administrator";
        public const string UserName = "User";

        [Key]
        public int Id { get; set; }

        [Required, MaxLength(64)]
        public string Name { get; set; }

        [Required, MaxLength(64)]
        public string NormalizedName { get; set; }

        [MaxLength(256)]
        public string Description { get; set; }

        /// <summary>Built-in role that must not be deleted or renamed.</summary>
        public bool IsSystem { get; set; }

        public virtual ICollection<AppUser> Users { get; set; } = new List<AppUser>();
    }
}
