using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Microsoft.EntityFrameworkCore;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>
    /// ADR-055: grupy obiektów ACL. Reguła o wartości <c>$nazwa</c> odwołuje się do grupy; przy budowie principala
    /// (<see cref="AclObjectExpander"/>) zamienia się na grupę OR z regułami dla wpisów grupy, więc cały dalszy kod
    /// (filtr SQL, test reguły, podgląd) widzi zwykłe reguły.
    /// </summary>
    public static class AclObjects
    {
        public const char ReferencePrefix = '$';
        public const int MaxNameLength = 100;

        public static bool IsReference(string value) => value != null && value.TrimStart().StartsWith(ReferencePrefix);

        /// <summary>Nazwa grupy z wartości <c>$nazwa</c> (przycięta); <c>false</c>, gdy nazwa jest pusta, za długa albo ma znaki sterujące.</summary>
        public static bool TryParseReference(string value, out string name)
        {
            name = null;
            if (!IsReference(value))
            {
                return false;
            }

            string n = value.Trim().Substring(1).Trim();
            if (n.Length == 0 || n.Length > MaxNameLength || n.Any(char.IsControl))
            {
                return false;
            }

            name = n;
            return true;
        }

        /// <summary>Rodzaje grup dozwolone dla typu reguły; pusta lista = typ nie używa grup (SMTP_LISTENER).</summary>
        public static AclObjectKind? KindFor(AccessRuleType type) => type switch
        {
            AccessRuleType.RECIPIENT_EMAIL or AccessRuleType.ENVELOPE_SENDER or AccessRuleType.HEADER_FROM => AclObjectKind.Email,
            AccessRuleType.SENDER_DOMAIN => AclObjectKind.Domain,
            AccessRuleType.SOURCE_IP or AccessRuleType.SOURCE_IP_SUBNET => AclObjectKind.Ip,
            _ => null,
        };

        /// <summary>Normalizuje wpis grupy zgodnie z jej rodzajem (jak wartość reguły odpowiedniego typu).</summary>
        public static bool TryNormalizeEntry(AclObjectKind kind, string raw, out string normalized, out string error)
        {
            switch (kind)
            {
                case AclObjectKind.Email:
                    return AccessRuleValueNormalizer.TryNormalize(AccessRuleType.RECIPIENT_EMAIL, raw, out normalized, out error);
                case AclObjectKind.Domain:
                    return AccessRuleValueNormalizer.TryNormalize(AccessRuleType.SENDER_DOMAIN, raw, out normalized, out error);
                case AclObjectKind.Ip:
                    return AccessRuleValueNormalizer.TryNormalize(
                        raw != null && raw.Contains('/') ? AccessRuleType.SOURCE_IP_SUBNET : AccessRuleType.SOURCE_IP, raw, out normalized, out error);
                default:
                    normalized = null;
                    error = "Unknown group kind.";
                    return false;
            }
        }

        /// <summary>Typ reguły, którym dopasowuje się wpis (dla IP: podsieć gdy zawiera '/').</summary>
        public static AccessRuleType RuleTypeForEntry(AclObjectKind kind, AccessRuleType referencingType, string value) => kind switch
        {
            AclObjectKind.Ip => value.Contains('/') ? AccessRuleType.SOURCE_IP_SUBNET : AccessRuleType.SOURCE_IP,
            _ => referencingType,
        };
    }

    /// <summary>Problemy z odwołaniami do grup (brak grupy, zły rodzaj) w migawce reguł.</summary>
    public static class AclObjectReferenceCheck
    {
        public static async Task<IReadOnlyList<string>> FindProblemsAsync(
            FakeSmtpDbContext dbContext, AccessRuleGroupSnapshot root, CancellationToken cancellationToken = default)
        {
            var refs = new List<AccessRuleSnapshot>();
            void Visit(AccessRuleGroupSnapshot g)
            {
                refs.AddRange(g.Rules.Where(r => AclObjects.IsReference(r.Value)));
                foreach (var c in g.ChildGroups) Visit(c);
            }

            Visit(root);
            var problems = new List<string>();
            if (refs.Count == 0) return problems;

            var names = refs.Select(r => AclObjectGroup.NormalizeName(r.Value.Substring(1))).Distinct().ToList();
            var kinds = await dbContext.AclObjectGroups.AsNoTracking().Where(g => names.Contains(g.NormalizedName))
                .ToDictionaryAsync(g => g.NormalizedName, g => g.Kind, cancellationToken);
            foreach (var r in refs)
            {
                if (!kinds.TryGetValue(AclObjectGroup.NormalizeName(r.Value.Substring(1)), out var kind))
                    problems.Add($"Object group '{r.Value.Substring(1)}' does not exist.");
                else if (AclObjects.KindFor(r.Type) != kind)
                    problems.Add($"Object group '{r.Value.Substring(1)}' holds {kind} entries and cannot be used with {r.Type}.");
            }

            return problems.Distinct().ToList();
        }
    }

    /// <summary>Zamienia odwołania <c>$nazwa</c> w migawce reguł na reguły z wpisów grup.</summary>
    public static class AclObjectExpander
    {
        public static async Task<IReadOnlyList<AccessRuleGroupSnapshot>> ExpandAsync(
            FakeSmtpDbContext dbContext, IReadOnlyList<AccessRuleGroupSnapshot> roots, CancellationToken cancellationToken = default)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            void Collect(AccessRuleGroupSnapshot g)
            {
                foreach (var r in g.Rules)
                {
                    if (AclObjects.TryParseReference(r.Value, out string n))
                    {
                        names.Add(AclObjectGroup.NormalizeName(n));
                    }
                }

                foreach (var c in g.ChildGroups)
                {
                    Collect(c);
                }
            }

            foreach (var root in roots)
            {
                Collect(root);
            }

            if (names.Count == 0)
            {
                return roots;
            }

            var found = await dbContext.AclObjectGroups.AsNoTracking()
                .Where(g => names.Contains(g.NormalizedName))
                .Select(g => new { g.NormalizedName, g.Kind, Values = g.Entries.Select(e => e.Value).ToList() })
                .ToListAsync(cancellationToken);
            var byName = found.ToDictionary(g => g.NormalizedName, g => (g.Kind, g.Values), StringComparer.Ordinal);

            AccessRuleGroupSnapshot Expand(AccessRuleGroupSnapshot g)
            {
                var rules = new List<AccessRuleSnapshot>();
                var children = g.ChildGroups.Select(Expand).ToList();
                foreach (var r in g.Rules)
                {
                    if (!AclObjects.TryParseReference(r.Value, out string n))
                    {
                        rules.Add(r);
                        continue;
                    }

                    // Brak grupy albo niezgodny rodzaj = reguła nie dopasowuje niczego (pusta grupa OR), nigdy odwrotnie.
                    var expanded = new List<AccessRuleSnapshot>();
                    if (byName.TryGetValue(AclObjectGroup.NormalizeName(n), out var group) && AclObjects.KindFor(r.Type) == group.Kind)
                    {
                        expanded.AddRange(group.Values.Select(v => new AccessRuleSnapshot(AclObjects.RuleTypeForEntry(group.Kind, r.Type, v), v)));
                    }

                    children.Add(new AccessRuleGroupSnapshot(AccessRuleGroupOperator.Or, expanded, Array.Empty<AccessRuleGroupSnapshot>()));
                }

                return new AccessRuleGroupSnapshot(g.Operator, rules, children);
            }

            return roots.Select(Expand).ToList();
        }
    }
}
