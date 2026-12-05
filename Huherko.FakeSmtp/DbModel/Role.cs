using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Rola użytkownika aplikacji (ADR-002). Role systemowe są seedowane migracją
    /// i mają stałe identyfikatory, aby kod mógł się do nich odwoływać bez zapytań.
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

        /// <summary>Rola wbudowana, której nie wolno usuwać ani zmieniać jej nazwy.</summary>
        public bool IsSystem { get; set; }

        public virtual ICollection<AppUser> Users { get; set; } = new List<AppUser>();
    }
}
