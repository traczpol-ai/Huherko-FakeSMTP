using System;
using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Grupa użytkowników (etap 3, ADR-053). Grupa nadaje swoim członkom te same uprawnienia co flagi konta
    /// (<see cref="AppUser.CanMarkMessagesRead"/> itd.). Uprawnienia efektywne użytkownika to suma uprawnień
    /// bezpośrednich i uprawnień wszystkich włączonych grup, do których należy; wyłączona grupa nie daje niczego.
    /// </summary>
    public class UserGroup
    {
        public long Id { get; set; }

        public string Name { get; set; }

        /// <summary>Nazwa po <see cref="NormalizeName"/>; unikalny indeks.</summary>
        public string NormalizedName { get; set; }

        public string Description { get; set; }

        public bool IsEnabled { get; set; } = true;

        public bool CanMarkMessagesRead { get; set; }

        public bool CanDeleteMessages { get; set; }

        public bool CanViewAllRecipients { get; set; }

        /// <summary>ADR-064: formaty eksportu nadawane członkom grupy (flagi <c>ExportFormats</c>); wyłączona grupa nie nadaje niczego.</summary>
        public int ExportFormats { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        public List<UserGroupMember> Members { get; set; } = new List<UserGroupMember>();

        public static string NormalizeName(string name) => name?.Trim().ToUpperInvariant();
    }

    /// <summary>Przynależność użytkownika do grupy (użytkownik może należeć do wielu grup).</summary>
    public class UserGroupMember
    {
        public long GroupId { get; set; }

        public UserGroup Group { get; set; }

        public Guid UserId { get; set; }

        public AppUser User { get; set; }

        public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    }
}
