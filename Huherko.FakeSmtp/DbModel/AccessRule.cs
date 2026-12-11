using System;
using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Grupa reguł dostępu użytkownika do wiadomości (etap 5c, ADR-006, ADR-022). Grupa łączy swoje reguły i grupy
    /// podrzędne operatorem <see cref="Operator"/>. W v1 każdy użytkownik ma jedną grupę główną z operatorem
    /// <see cref="AccessRuleGroupOperator.Or"/>; model dopuszcza grupy zagnieżdżone i AND na przyszłość.
    /// Grupy główne (bez rodzica) jednego użytkownika łączą się przez OR.
    /// </summary>
    public class AccessRuleGroup
    {
        public long Id { get; set; }

        /// <summary>Właściciel reguł: użytkownik albo (ADR-056) grupa użytkowników; dokładnie jedno z pól jest ustawione.</summary>
        public Guid? UserId { get; set; }

        public AppUser User { get; set; }

        /// <summary>ADR-056: reguły grupy dotyczą wszystkich członków włączonej grupy (łączone przez OR z regułami własnymi).</summary>
        public long? UserGroupId { get; set; }

        public UserGroup UserGroup { get; set; }

        public AccessRuleGroupOperator Operator { get; set; } = AccessRuleGroupOperator.Or;

        /// <summary><c>null</c> = grupa główna użytkownika.</summary>
        public long? ParentGroupId { get; set; }

        public AccessRuleGroup ParentGroup { get; set; }

        /// <summary>Wyłączona grupa nie dopasowuje niczego (ani jej reguły, ani grupy podrzędne).</summary>
        public bool IsEnabled { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public List<AccessRuleGroup> ChildGroups { get; set; } = new List<AccessRuleGroup>();

        public List<AccessRule> Rules { get; set; } = new List<AccessRule>();
    }

    /// <summary>
    /// Pojedyncza reguła dostępu (etap 5c, ADR-006, ADR-022). <see cref="Value"/> jest zapisywana w postaci
    /// znormalizowanej przez <see cref="Server.Acl.AccessRuleValueNormalizer"/> (ta sama normalizacja co pola
    /// wiadomości z etapu 5a), dopasowanie jest dokładne.
    /// </summary>
    public class AccessRule
    {
        public long Id { get; set; }

        public long GroupId { get; set; }

        public AccessRuleGroup Group { get; set; }

        public AccessRuleType Type { get; set; }

        public string Value { get; set; }

        public bool IsEnabled { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public enum AccessRuleGroupOperator
    {
        /// <summary>Wystarczy jedna pasująca reguła lub grupa podrzędna. Pusta grupa OR nie dopasowuje niczego.</summary>
        Or = 0,

        /// <summary>Muszą pasować wszystkie reguły i grupy podrzędne. Pusta grupa AND nie dopasowuje niczego (deny by default).</summary>
        And = 1,
    }

    /// <summary>Typy reguł z ADR-006. W bazie zapisywane jako tekst (np. <c>RECIPIENT_EMAIL</c>).</summary>
    public enum AccessRuleType
    {
        /// <summary>Odbiorca z koperty (RCPT TO) dostarczony do tej kopii wiadomości.</summary>
        RECIPIENT_EMAIL = 1,

        /// <summary>Nadawca z koperty (MAIL FROM).</summary>
        ENVELOPE_SENDER = 2,

        /// <summary>Pierwszy adres z nagłówka From.</summary>
        HEADER_FROM = 3,

        /// <summary>Domena nadawcy z koperty LUB z nagłówka From (decyzja właściciela nr 3).</summary>
        SENDER_DOMAIN = 4,

        /// <summary>Zdalny adres IP połączenia SMTP.</summary>
        SOURCE_IP = 5,

        /// <summary>Zdalny adres IP w podsieci CIDR (np. <c>10.0.0.0/8</c>).</summary>
        SOURCE_IP_SUBNET = 6,

        /// <summary>Listener SMTP: <c>port</c> albo <c>adres:port</c> (do etapu 11 bez encji Listener).</summary>
        SMTP_LISTENER = 7,
    }
}
