using System;
using System.Collections.Generic;
using System.Linq;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Acl
{
    public sealed class AccessExpressionResult
    {
        public AccessRuleGroupSnapshot Root { get; init; }

        /// <summary>Błędy z pozycją (od 1) w tekście. Puste = wyrażenie poprawne.</summary>
        public IReadOnlyList<AccessExpressionError> Errors { get; init; } = Array.Empty<AccessExpressionError>();

        public bool Succeeded => Errors.Count == 0 && Root != null;
    }

    /// <summary>
    /// ADR-054: wyrażenia reguł dostępu, np.
    /// <c>(RECIPIENT_EMAIL = "a@x.pl" OR SENDER_DOMAIN = x.pl) AND SOURCE_IP_SUBNET = 10.0.0.0/8</c>.
    /// Parsowanie robi <see cref="ExpressionCore"/>; tu tylko słownik pól ACL i zamiana drzewa na migawkę reguł.
    /// Wartości przechodzą przez <see cref="AccessRuleValueNormalizer"/> (jak reguły z formularza).
    /// </summary>
    public static class AccessExpression
    {
        public const int MaxLength = 4000;
        public const int MaxDepth = 8;
        public const int MaxRules = 200;

        private static readonly ExprLimits Limits = new ExprLimits { MaxLength = MaxLength, MaxDepth = MaxDepth, MaxRules = MaxRules };

        private sealed class Dictionary : IExprDictionary
        {
            public IReadOnlyList<string> TypeNames { get; } = Enum.GetNames<AccessRuleType>();

            public bool TryNormalize(string typeName, string raw, out string normalized, out string error) =>
                AccessRuleValueNormalizer.TryNormalize(Enum.Parse<AccessRuleType>(typeName), raw, out normalized, out error);
        }

        public static AccessExpressionResult Parse(string text)
        {
            var (root, errors) = ExpressionCore.Parse(text, new Dictionary(), Limits);
            return errors.Count > 0
                ? new AccessExpressionResult { Errors = errors }
                : new AccessExpressionResult { Root = ToSnapshot(root) };
        }

        /// <summary>Zapisuje migawkę jako tekst, który <see cref="Parse"/> odczyta do równoważnego drzewa.</summary>
        public static string Format(AccessRuleGroupSnapshot group) => ExpressionCore.Format(ToNode(group));

        private static ExprNode ToNode(AccessRuleGroupSnapshot group)
        {
            var items = new List<ExprNode>();
            items.AddRange((group.Rules ?? Array.Empty<AccessRuleSnapshot>()).Select(r => new ExprNode { Type = r.Type.ToString(), Value = r.Value }));
            items.AddRange((group.ChildGroups ?? Array.Empty<AccessRuleGroupSnapshot>()).Select(ToNode));
            return new ExprNode { IsAnd = group.Operator == AccessRuleGroupOperator.And, Items = items };
        }

        private static AccessRuleGroupSnapshot ToSnapshot(ExprNode node)
        {
            if (node.IsLeaf)
            {
                return new AccessRuleGroupSnapshot(AccessRuleGroupOperator.Or, new[] { ToRule(node) }, Array.Empty<AccessRuleGroupSnapshot>());
            }

            var op = node.IsAnd ? AccessRuleGroupOperator.And : AccessRuleGroupOperator.Or;
            var rules = new List<AccessRuleSnapshot>();
            var children = new List<AccessRuleGroupSnapshot>();
            Flatten(node, node.IsAnd, rules, children);
            return new AccessRuleGroupSnapshot(op, rules, children);
        }

        private static void Flatten(ExprNode node, bool isAnd, List<AccessRuleSnapshot> rules, List<AccessRuleGroupSnapshot> children)
        {
            foreach (ExprNode item in node.Items)
            {
                if (item.IsLeaf)
                {
                    rules.Add(ToRule(item));
                }
                else if (item.IsAnd == isAnd)
                {
                    Flatten(item, isAnd, rules, children);
                }
                else
                {
                    children.Add(ToSnapshot(item));
                }
            }
        }

        private static AccessRuleSnapshot ToRule(ExprNode leaf) => new AccessRuleSnapshot(Enum.Parse<AccessRuleType>(leaf.Type), leaf.Value);
    }
}
