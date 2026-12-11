using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Reguła poczty jednego użytkownika (ADR-060). Działa tylko na widok właściciela (folder, przeczytanie, ważność,
    /// kategorie, indywidualne usunięcie) i nigdy nie zmienia wiadomości ani widoku innych użytkowników.
    /// Warunki i akcje są zapisane jako JSON (<c>MailRuleCondition[]</c> i <c>MailRuleAction[]</c>).
    /// </summary>
    public class UserMailRule
    {
        public Guid Id { get; set; }

        public Guid UserId { get; set; }
        public AppUser User { get; set; }

        public string Name { get; set; }

        /// <summary>Mniejsza liczba = wcześniej. Remis rozstrzyga <see cref="CreatedAt"/>.</summary>
        public int Priority { get; set; }

        public bool IsEnabled { get; set; } = true;

        /// <summary>Po dopasowaniu tej reguły kolejne nie są sprawdzane.</summary>
        public bool StopProcessing { get; set; }

        /// <summary><c>true</c> = wszystkie warunki muszą pasować (AND), <c>false</c> = wystarczy jeden (OR).</summary>
        public bool MatchAll { get; set; } = true;

        public string ConditionsJson { get; set; }

        public string ActionsJson { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
