using System;
using System.Collections.Generic;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Reguła przekierowania (relay) zdefiniowana przez administratora (ADR-048). Reguły są sprawdzane po kolei
    /// (<see cref="SortOrder"/>) osobno dla każdego odbiorcy; pierwsza włączona reguła, której wszystkie warunki pasują,
    /// decyduje (<see cref="Action"/>). Brak pasującej reguły = wiadomość nie wychodzi. Brak reguł = nic nie wychodzi,
    /// nawet gdy relay jest włączony: nie ma żadnych reguł domyślnych.
    /// </summary>
    public class RelayRule
    {
        public long Id { get; set; }

        /// <summary>Nazwa dla administratora (np. „Testy klienta X”); nie musi być unikalna.</summary>
        public string Name { get; set; }

        public bool IsEnabled { get; set; } = true;

        /// <summary>Kolejność sprawdzania, od 0. Zapis całej listy nadaje kolejne numery.</summary>
        public int SortOrder { get; set; }

        public RelayRuleAction Action { get; set; } = RelayRuleAction.FORWARD;

        /// <summary>Kiedy reguła działa: przy odbiorze wiadomości, przy ręcznej wysyłce administratora albo w obu przypadkach.</summary>
        public RelayRuleScope Scope { get; set; } = RelayRuleScope.AUTOMATIC;

        /// <summary>
        /// Dla <see cref="RelayRuleAction.REDIRECT"/>: znormalizowane adresy docelowe rozdzielone przecinkami
        /// (<see cref="Server.Acl.AclAddressNormalizer"/>). Dla innych akcji <c>null</c>.
        /// </summary>
        public string RedirectTo { get; set; }

        /// <summary>
        /// Serwer SMTP, do którego reguła wysyła (adres IP albo nazwa DNS, znormalizowane). Wymagany dla FORWARD i REDIRECT
        /// (serwer relay ustawia się wyłącznie w regułach, ADR-090); dla <see cref="RelayRuleAction.BLOCK"/> zawsze <c>null</c>.
        /// </summary>
        public string TargetHost { get; set; }

        /// <summary>Port serwera docelowego (1–65535); <c>null</c> przy <see cref="TargetHost"/> = <c>null</c>.</summary>
        public int? TargetPort { get; set; }

        /// <summary>Tryb TLS połączenia z serwerem docelowym (nazwa <c>MailKit.Security.SecureSocketOptions</c>).</summary>
        public string TargetTlsMode { get; set; }

        /// <summary>Login do serwera docelowego (ADR-090); <c>null</c> = połączenie bez uwierzytelnienia.</summary>
        public string TargetLogin { get; set; }

        /// <summary>
        /// Hasło do serwera docelowego. Zapisane w bazie tak samo jak dawne hasło z ustawień relay; nigdy nie jest
        /// zwracane przez API ani zapisywane w audycie.
        /// </summary>
        public string TargetPassword { get; set; }

        /// <summary>Adres nadawcy (koperta i nagłówek From) przy wysyłce przez tę regułę; <c>null</c> = oryginalny nadawca.</summary>
        public string SenderAddress { get; set; }

        /// <summary>
        /// ADR-057: warunki jako wyrażenie z AND, OR i nawiasami w postaci kanonicznej (<c>POLE = "wartość"</c>, odwołania
        /// <c>$grupa</c>). <c>null</c> = reguła z dawnego modelu: wtedy decydują <see cref="Conditions"/> (OR w obrębie typu,
        /// AND między typami), które są wyświetlane jako równoważne wyrażenie.
        /// </summary>
        public string ConditionExpression { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public List<RelayRuleCondition> Conditions { get; set; } = new List<RelayRuleCondition>();
    }

    /// <summary>
    /// Warunek reguły relay. Warunki tego samego typu łączą się przez OR (np. dwie domeny nadawcy), warunki różnych
    /// typów przez AND. <see cref="Value"/> jest zapisywana w postaci znormalizowanej przez
    /// <see cref="Server.Relay.RelayRuleValueNormalizer"/>.
    /// </summary>
    public class RelayRuleCondition
    {
        public long Id { get; set; }

        public long RuleId { get; set; }

        public RelayRule Rule { get; set; }

        public RelayRuleConditionType Type { get; set; }

        public string Value { get; set; }
    }

    /// <summary>Typy warunków reguł relay. W bazie zapisywane jako tekst (np. <c>SENDER_DOMAIN</c>).</summary>
    public enum RelayRuleConditionType
    {
        /// <summary>Adres nadawcy: z koperty (MAIL FROM) LUB z nagłówka From.</summary>
        SENDER_EMAIL = 1,

        /// <summary>Domena nadawcy z koperty LUB z nagłówka From; <c>*.example.com</c> = poddomeny.</summary>
        SENDER_DOMAIN = 2,

        /// <summary>Adres odbiorcy, dla którego zapada decyzja (RCPT TO tej kopii albo adres podany przy ręcznej wysyłce).</summary>
        RECIPIENT_EMAIL = 3,

        /// <summary>Domena odbiorcy; <c>*.example.com</c> = poddomeny.</summary>
        RECIPIENT_DOMAIN = 4,

        /// <summary>Adres IP serwera, który połączył się z Huherko FakeSMTP (adres albo podsieć CIDR).</summary>
        SOURCE_IP = 5,

        /// <summary>Nazwa serwera, który połączył się z Huherko FakeSMTP (HELO/EHLO); <c>*.example.com</c> = poddomeny.</summary>
        SOURCE_HOST = 6,

        /// <summary>Nazwa dowolnego serwera z nagłówków <c>Received</c> (serwery pośrednie); <c>*.example.com</c> = poddomeny.</summary>
        RELAY_HOST = 7,

        /// <summary>Adres IP dowolnego serwera z nagłówków <c>Received</c> (adres albo podsieć CIDR).</summary>
        RELAY_IP = 8,
    }

    public enum RelayRuleAction
    {
        /// <summary>Przekaż do odbiorcy, dla którego zapadła decyzja (ręcznie: pozwól wysłać na ten adres).</summary>
        FORWARD = 1,

        /// <summary>Przekaż na adresy z <see cref="RelayRule.RedirectTo"/> zamiast do odbiorcy (tylko przy odbiorze).</summary>
        REDIRECT = 2,

        /// <summary>Nie przekazuj (wyjątek od reguł niżej na liście).</summary>
        BLOCK = 3,
    }

    public enum RelayRuleScope
    {
        /// <summary>Automatycznie przy odbiorze wiadomości przez SMTP.</summary>
        AUTOMATIC = 1,

        /// <summary>Ręczny relay, odpowiedź i nowa wiadomość wysyłane przez administratora.</summary>
        MANUAL = 2,

        /// <summary>Oba przypadki.</summary>
        BOTH = 3,
    }
}
