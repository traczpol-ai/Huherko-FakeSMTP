using System;
using System.Collections.Generic;
using System.Linq;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>Wartości grup obiektów ACL użyte w wyrażeniu relay (po znormalizowanej nazwie): rodzaj i wpisy.</summary>
    public sealed class RelayGroupResolver
    {
        public static RelayGroupResolver Empty { get; } = new RelayGroupResolver(new Dictionary<string, (AclObjectKind, IReadOnlyList<string>)>());

        private readonly IReadOnlyDictionary<string, (AclObjectKind Kind, IReadOnlyList<string> Values)> groups;

        public RelayGroupResolver(IReadOnlyDictionary<string, (AclObjectKind Kind, IReadOnlyList<string> Values)> groups)
        {
            this.groups = groups;
        }

        /// <summary>Wpisy grupy <c>$nazwa</c> albo <c>null</c>, gdy grupa nie istnieje lub ma inny rodzaj niż oczekiwany.</summary>
        public IReadOnlyList<string> Resolve(string reference, AclObjectKind expectedKind)
        {
            return AclObjects.TryParseReference(reference, out string name)
                && groups.TryGetValue(AclObjectGroup.NormalizeName(name), out var group) && group.Kind == expectedKind
                ? group.Values
                : null;
        }
    }

    /// <summary>
    /// ADR-057: warunki polityk relay jako wyrażenie z AND, OR i nawiasami (wspólny parser <see cref="ExpressionCore"/>).
    /// Pola to <see cref="RelayRuleConditionType"/>; wartość <c>$grupa</c> (albo <c>POLE IN grupa</c>) odwołuje się do grupy
    /// obiektów ACL i jest zamieniana na OR wpisów grupy przy tworzeniu migawki reguły.
    /// </summary>
    public static class RelayExpression
    {
        public static IReadOnlyList<string> FieldNames { get; } = Enum.GetNames<RelayRuleConditionType>();

        /// <summary>Rodzaj grupy obiektów, jakiego wymaga pole; <c>null</c> = pole nie przyjmuje grup (nazwy serwerów ze znakiem *).</summary>
        public static AclObjectKind? KindFor(RelayRuleConditionType type) => type switch
        {
            RelayRuleConditionType.SENDER_EMAIL or RelayRuleConditionType.RECIPIENT_EMAIL => AclObjectKind.Email,
            RelayRuleConditionType.SENDER_DOMAIN or RelayRuleConditionType.RECIPIENT_DOMAIN => AclObjectKind.Domain,
            RelayRuleConditionType.SOURCE_IP or RelayRuleConditionType.RELAY_IP => AclObjectKind.Ip,
            _ => null,
        };

        private sealed class RelayDictionary : IExprDictionary
        {
            public IReadOnlyList<string> TypeNames => FieldNames;

            public bool TryNormalize(string typeName, string raw, out string normalized, out string error)
            {
                var type = Enum.Parse<RelayRuleConditionType>(typeName);
                if (AclObjects.IsReference(raw))
                {
                    normalized = null;
                    if (KindFor(type) == null)
                    {
                        error = $"Object groups cannot be used with {typeName}.";
                        return false;
                    }

                    if (!AclObjects.TryParseReference(raw, out string name))
                    {
                        error = "The object group reference must be $ followed by the group name (1 to 100 characters).";
                        return false;
                    }

                    normalized = AclObjects.ReferencePrefix + name;
                    error = null;
                    return true;
                }

                return RelayRuleValueNormalizer.TryNormalize(type, raw, out normalized, out error);
            }
        }

        public static (ExprNode Root, IReadOnlyList<AccessExpressionError> Errors) Parse(string text) =>
            ExpressionCore.Parse(text, new RelayDictionary(), new ExprLimits { MaxLength = 4000, MaxDepth = 8, MaxRules = 50 });

        /// <summary>Dawne warunki (OR w obrębie typu, AND między typami) jako równoważne drzewo wyrażenia; <c>null</c> bez warunków.</summary>
        public static ExprNode FromConditions(IEnumerable<RelayRuleCondition> conditions)
        {
            var byType = conditions.GroupBy(c => c.Type).OrderBy(g => g.Key)
                .Select(g => g.Select(c => new ExprNode { Type = g.Key.ToString(), Value = c.Value }).ToList())
                .Select(list => list.Count == 1 ? list[0] : new ExprNode { IsAnd = false, Items = list })
                .ToList();
            return byType.Count == 0 ? null : byType.Count == 1 ? byType[0] : new ExprNode { IsAnd = true, Items = byType };
        }

        public static IEnumerable<string> References(ExprNode node)
        {
            if (node == null)
            {
                yield break;
            }

            if (node.IsLeaf)
            {
                if (AclObjects.IsReference(node.Value))
                {
                    yield return node.Value;
                }

                yield break;
            }

            foreach (string r in node.Items.SelectMany(References))
            {
                yield return r;
            }
        }

        /// <summary>Odwołania do grup, których nie ma albo które mają zły rodzaj (komunikaty dla administratora).</summary>
        public static IReadOnlyList<string> FindProblems(ExprNode node, IReadOnlyDictionary<string, AclObjectKind> kindsByNormalizedName)
        {
            var problems = new List<string>();
            void Visit(ExprNode n)
            {
                if (n.IsLeaf)
                {
                    if (!AclObjects.IsReference(n.Value)) return;
                    string name = n.Value.Substring(1);
                    var type = Enum.Parse<RelayRuleConditionType>(n.Type);
                    if (!kindsByNormalizedName.TryGetValue(AclObjectGroup.NormalizeName(name), out var kind))
                        problems.Add($"Object group '{name}' does not exist.");
                    else if (KindFor(type) != kind)
                        problems.Add($"Object group '{name}' holds {kind} entries and cannot be used with {type}.");
                    return;
                }

                foreach (var i in n.Items) Visit(i);
            }

            if (node != null) Visit(node);
            return problems.Distinct().ToList();
        }

        /// <summary>Zamienia liście <c>$grupa</c> na OR wpisów; brak grupy albo zły rodzaj = pusta grupa OR (nic nie pasuje).</summary>
        public static ExprNode Expand(ExprNode node, RelayGroupResolver resolver)
        {
            if (node == null)
            {
                return null;
            }

            if (!node.IsLeaf)
            {
                return new ExprNode { IsAnd = node.IsAnd, Items = node.Items.Select(i => Expand(i, resolver)).ToList() };
            }

            if (!AclObjects.IsReference(node.Value))
            {
                return node;
            }

            var type = Enum.Parse<RelayRuleConditionType>(node.Type);
            AclObjectKind? kind = KindFor(type);
            IReadOnlyList<string> values = kind == null ? null : resolver.Resolve(node.Value, kind.Value);
            return new ExprNode
            {
                IsAnd = false,
                Items = (values ?? Array.Empty<string>()).Select(v => new ExprNode { Type = node.Type, Value = v }).ToList(),
            };
        }

        /// <summary>Ocena drzewa; pusta grupa (AND albo OR) nie pasuje do niczego (domyślnie blokada).</summary>
        public static bool Evaluate(ExprNode node, Func<RelayRuleConditionType, string, bool> leafMatches)
        {
            if (node == null)
            {
                return false;
            }

            if (node.IsLeaf)
            {
                return leafMatches(Enum.Parse<RelayRuleConditionType>(node.Type), node.Value);
            }

            if (node.Items.Count == 0)
            {
                return false;
            }

            return node.IsAnd
                ? node.Items.All(i => Evaluate(i, leafMatches))
                : node.Items.Any(i => Evaluate(i, leafMatches));
        }
    }
}
