using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Jawny dostęp do jednej wiadomości (ADR-061), niezależny od reguł ACL po odbiorcach: dla użytkownika
    /// (<see cref="UserId"/>) albo grupy użytkowników (<see cref="UserGroupId"/>), dokładnie jedno z dwóch.
    /// Nadawany przy imporcie .eml/.msg; ustala widoczność wiadomości, nie zmienia indywidualnych folderów ani stanu.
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
