using System;
using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>Rodzaj wpisów grupy obiektów ACL. Jedna grupa ma jeden rodzaj (ADR-055).</summary>
    public enum AclObjectKind
    {
        /// <summary>Adresy IP i podsieci CIDR (dla reguł SOURCE_IP i SOURCE_IP_SUBNET).</summary>
        Ip = 1,

        /// <summary>Adresy e-mail (dla reguł RECIPIENT_EMAIL, ENVELOPE_SENDER, HEADER_FROM).</summary>
        Email = 2,

        /// <summary>Domeny (dla reguł SENDER_DOMAIN).</summary>
        Domain = 3,
    }

    /// <summary>
    /// Nazwana lista wartości używana w regułach dostępu zamiast wielu pojedynczych reguł (ADR-055). Reguła
    /// odwołuje się do grupy przez <c>$nazwa</c>; zmiana wpisów działa od następnego żądania.
    /// </summary>
    public class AclObjectGroup
    {
        public long Id { get; set; }

        public string Name { get; set; }

        /// <summary>Nazwa po <see cref="NormalizeName"/>; unikalny indeks.</summary>
        public string NormalizedName { get; set; }

        public string Description { get; set; }

        public AclObjectKind Kind { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }

        public List<AclObjectEntry> Entries { get; set; } = new List<AclObjectEntry>();

        public static string NormalizeName(string name) => name?.Trim().ToUpperInvariant();
    }

    /// <summary>Wpis grupy obiektów; <see cref="Value"/> jest w postaci znormalizowanej jak wartość reguły.</summary>
    public class AclObjectEntry
    {
        public long Id { get; set; }

        public long GroupId { get; set; }

        public AclObjectGroup Group { get; set; }

        public string Value { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
