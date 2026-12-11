using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Powiązanie konta lokalnego z tożsamością Entra ID (ADR-063). Stałym kluczem jest para (dzierżawca, identyfikator
    /// obiektu <c>oid</c>), nie adres e-mail. Wpis bez <see cref="ObjectId"/> to oczekujące powiązanie: przy pierwszym
    /// logowaniu dopasowuje się je po <see cref="ExpectedUpn"/> i od tej chwili liczy się wyłącznie <c>oid</c>.
    /// </summary>
    public class UserExternalIdentity
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid UserId { get; set; }

        public AppUser User { get; set; }

        public string TenantId { get; set; }

        /// <summary>Znormalizowany (małe litery) <c>oid</c>; null = powiązanie oczekuje na pierwsze logowanie.</summary>
        public string ObjectId { get; set; }

        /// <summary>Oczekiwany UPN/e-mail (małe litery) do jednorazowego dopasowania przy pierwszym logowaniu.</summary>
        public string ExpectedUpn { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? LinkedAt { get; set; }

        public DateTime? LastLoginAt { get; set; }
    }
}
