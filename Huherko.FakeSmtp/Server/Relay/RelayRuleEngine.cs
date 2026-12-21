using System;
using System.Collections.Generic;
using System.Linq;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>Droga wysyłki, dla której zapada decyzja.</summary>
    public enum RelayMode
    {
        /// <summary>Wiadomość właśnie odebrana przez SMTP (auto-relay).</summary>
        Automatic,

        /// <summary>Ręczny relay, odpowiedź albo nowa wiadomość z panelu.</summary>
        Manual,
    }

    /// <summary>Serwer SMTP wskazany w regule (ADR-048): adres IP albo nazwa DNS, port i tryb TLS.</summary>
    public sealed record RelayTargetServer(string Host, int Port, MailKit.Security.SecureSocketOptions TlsMode)
    {
        /// <summary>ADR-090: login do serwera; puste = bez uwierzytelnienia.</summary>
        public string Login { get; init; }

        /// <summary>ADR-090: hasło do serwera (nigdy w logach: <see cref="ToString"/> go pomija).</summary>
        public string Password { get; init; }

        /// <summary>ADR-090: adres nadawcy dla tej reguły; puste = oryginalny nadawca.</summary>
        public string SenderAddress { get; init; }

        public override string ToString() => (Host.Contains(':') ? $"[{Host}]" : Host) + ":" + Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Niezmienna kopia reguły relay do oceny bez bazy (ADR-048).</summary>
    public sealed class RelayRuleSnapshot
    {
        public long Id { get; init; }
        public string Name { get; init; }
        public RelayRuleAction Action { get; init; }
        public RelayRuleScope Scope { get; init; }
        public IReadOnlyList<string> RedirectTo { get; init; } = Array.Empty<string>();

        /// <summary>Serwer docelowy reguły (ADR-090: wymagany dla FORWARD i REDIRECT); <c>null</c> = reguła bez serwera, nic nie wychodzi.</summary>
        public RelayTargetServer Target { get; init; }

        /// <summary>
        /// ADR-057: warunki jako drzewo AND/OR z już rozwiniętymi grupami obiektów. Gdy ustawione, decyduje zamiast
        /// <see cref="Conditions"/>; <c>null</c> = ocena po <see cref="Conditions"/> (testy i kod sprzed ADR-057).
        /// </summary>
        public ExprNode Expression { get; init; }

        /// <summary>Wartości warunków pogrupowane po typie: OR w grupie, AND między grupami.</summary>
        public IReadOnlyDictionary<RelayRuleConditionType, IReadOnlyList<string>> Conditions { get; init; }
            = new Dictionary<RelayRuleConditionType, IReadOnlyList<string>>();

        public bool AppliesTo(RelayMode mode) => mode == RelayMode.Automatic
            ? Scope is RelayRuleScope.AUTOMATIC or RelayRuleScope.BOTH
            : Scope is RelayRuleScope.MANUAL or RelayRuleScope.BOTH;

        public static RelayRuleSnapshot From(RelayRule rule, RelayGroupResolver groups = null) => new RelayRuleSnapshot
        {
            Expression = RelayExpression.Expand(EffectiveExpression(rule), groups ?? RelayGroupResolver.Empty),
            Id = rule.Id,
            Name = rule.Name,
            Action = rule.Action,
            Scope = rule.Scope,
            RedirectTo = SplitAddresses(rule.RedirectTo),
            Target = string.IsNullOrEmpty(rule.TargetHost)
                ? null
                : new RelayTargetServer(rule.TargetHost, rule.TargetPort ?? 25,
                    Enum.TryParse(rule.TargetTlsMode, true, out MailKit.Security.SecureSocketOptions tls) ? tls : MailKit.Security.SecureSocketOptions.Auto)
                {
                    Login = string.IsNullOrEmpty(rule.TargetLogin) ? null : rule.TargetLogin,
                    Password = string.IsNullOrEmpty(rule.TargetLogin) ? null : rule.TargetPassword,
                    SenderAddress = string.IsNullOrWhiteSpace(rule.SenderAddress) ? null : rule.SenderAddress,
                },
            Conditions = rule.Conditions
                .GroupBy(c => c.Type)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(c => c.Value).ToList()),
        };

        /// <summary>Drzewo warunków reguły: zapisane wyrażenie albo (dawny model) równoważne drzewo z warunków. Nieczytelny zapis = pusta grupa (nic nie pasuje).</summary>
        internal static ExprNode EffectiveExpression(RelayRule rule)
        {
            if (string.IsNullOrWhiteSpace(rule.ConditionExpression))
            {
                return RelayExpression.FromConditions(rule.Conditions);
            }

            var (root, errors) = RelayExpression.Parse(rule.ConditionExpression);
            return errors.Count == 0 ? root : new ExprNode { IsAnd = false, Items = new List<ExprNode>() };
        }

        internal static IReadOnlyList<string> SplitAddresses(string value) =>
            string.IsNullOrWhiteSpace(value)
                ? Array.Empty<string>()
                : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>Decyzja dla jednego odbiorcy.</summary>
    public sealed record RelayDecision(string Recipient, RelayRuleSnapshot Rule, IReadOnlyList<string> Targets)
    {
        /// <summary>Żadna reguła nie pasuje: wiadomość nie wychodzi (domyślnie blokada).</summary>
        public bool IsNoMatch => Rule == null;

        public bool IsAllowed => Targets.Count > 0;

        /// <summary>Serwer, przez który wychodzi wiadomość; <c>null</c> = reguła bez serwera (nic nie wychodzi).</summary>
        public RelayTargetServer Server => Rule?.Target;
    }

    /// <summary>
    /// Ocena reguł relay (ADR-048), bez bazy i bez sieci. Reguły sprawdzane w podanej kolejności; pierwsza reguła
    /// pasująca dla danego odbiorcy i drogi wysyłki decyduje. Brak pasującej reguły = blokada.
    /// </summary>
    public static class RelayRuleEngine
    {
        public static RelayDecision Decide(IEnumerable<RelayRuleSnapshot> rules, RelayMessageFacts facts, string recipient, RelayMode mode)
        {
            NormalizedAddress normalizedRecipient = NormalizeRecipient(recipient);
            facts ??= RelayMessageFacts.Empty;

            foreach (RelayRuleSnapshot rule in rules ?? Enumerable.Empty<RelayRuleSnapshot>())
            {
                if (!rule.AppliesTo(mode) || !Matches(rule, facts, normalizedRecipient))
                {
                    continue;
                }

                IReadOnlyList<string> targets = rule.Action switch
                {
                    RelayRuleAction.FORWARD => normalizedRecipient?.Address != null && normalizedRecipient.Domain != null
                        ? new[] { normalizedRecipient.Address }
                        : Array.Empty<string>(),
                    RelayRuleAction.REDIRECT => rule.RedirectTo,
                    _ => Array.Empty<string>(),
                };

                return new RelayDecision(recipient, rule, targets);
            }

            return new RelayDecision(recipient, null, Array.Empty<string>());
        }

        /// <summary>Adres odbiorcy z samego adresu albo z postaci <c>Nazwa &lt;adres&gt;</c>.</summary>
        public static NormalizedAddress NormalizeRecipient(string recipient)
        {
            if (string.IsNullOrWhiteSpace(recipient))
            {
                return null;
            }

            NormalizedAddress direct = AclAddressNormalizer.Normalize(recipient);
            if (direct != null)
            {
                return direct;
            }

            return MimeKit.MailboxAddress.TryParse(recipient, out MimeKit.MailboxAddress parsed)
                ? AclAddressNormalizer.Normalize(parsed.Address)
                : null;
        }

        /// <summary>Wszystkie warunki reguły (AND między typami, OR w obrębie typu). Reguła bez warunków nie pasuje do niczego.</summary>
        public static bool Matches(RelayRuleSnapshot rule, RelayMessageFacts facts, NormalizedAddress recipient)
        {
            if (rule.Expression != null)
            {
                return RelayExpression.Evaluate(rule.Expression, (type, value) => ConditionMatches(type, value, facts, recipient));
            }

            if (rule.Conditions.Count == 0)
            {
                return false;
            }

            foreach (var (type, values) in rule.Conditions)
            {
                if (!values.Any(v => ConditionMatches(type, v, facts, recipient)))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool ConditionMatches(RelayRuleConditionType type, string value, RelayMessageFacts facts, NormalizedAddress recipient) =>
            type switch
            {
                RelayRuleConditionType.SENDER_EMAIL => facts.SenderAddresses.Contains(value, StringComparer.Ordinal),
                RelayRuleConditionType.SENDER_DOMAIN => facts.SenderDomains.Any(d => RelayRuleValueNormalizer.DomainMatches(value, d)),
                RelayRuleConditionType.RECIPIENT_EMAIL => recipient?.Address != null && string.Equals(recipient.Address, value, StringComparison.Ordinal),
                RelayRuleConditionType.RECIPIENT_DOMAIN => RelayRuleValueNormalizer.DomainMatches(value, recipient?.Domain),
                RelayRuleConditionType.SOURCE_IP => RelayRuleValueNormalizer.IpMatches(value, facts.ClientIp),
                RelayRuleConditionType.SOURCE_HOST => RelayRuleValueNormalizer.DomainMatches(value, facts.ClientName),
                RelayRuleConditionType.RELAY_HOST => facts.ReceivedHosts.Any(h => RelayRuleValueNormalizer.DomainMatches(value, h)),
                RelayRuleConditionType.RELAY_IP => facts.ReceivedIps.Any(ip => RelayRuleValueNormalizer.IpMatches(value, ip)),
                _ => false,
            };
    }
}
