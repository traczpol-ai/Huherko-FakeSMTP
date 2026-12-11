using System;
using System.Collections.Generic;
using System.Linq;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>ADR-054: most między tekstowym wyrażeniem a istniejącym zapisem reguł (grupy AND/OR).</summary>
    public static class AccessExpressionConverter
    {
        /// <summary>Migawka na wejście zapisu reguł: jedna grupa główna z całą strukturą wyrażenia.</summary>
        public static AccessRulesInput ToInput(AccessRuleGroupSnapshot root, string expectedVersion = null) =>
            new AccessRulesInput { ExpectedVersion = expectedVersion, Groups = new List<AccessRuleGroupInput> { ToGroup(root) } };

        private static AccessRuleGroupInput ToGroup(AccessRuleGroupSnapshot g) => new AccessRuleGroupInput
        {
            Operator = g.Operator == AccessRuleGroupOperator.And ? "AND" : "OR",
            IsEnabled = true,
            Rules = g.Rules.Select(r => new AccessRuleInput { Type = r.Type.ToString(), Value = r.Value, IsEnabled = true }).ToList(),
            Groups = g.ChildGroups.Select(ToGroup).ToList(),
        };

        /// <summary>
        /// Zapisane reguły jako wyrażenie. Pomijane są wyłączone reguły i grupy (nic nie dopasowują); kilka grup głównych
        /// jest łączonych przez OR, tak jak robi to silnik. Zwraca <c>null</c>, gdy nie ma żadnej włączonej reguły.
        /// </summary>
        public static AccessRuleGroupSnapshot FromView(AccessRulesView view)
        {
            var roots = (view?.Groups ?? Array.Empty<AccessRuleGroupView>()).Select(FromGroup).Where(g => g != null).ToList();
            if (roots.Count == 0)
            {
                return null;
            }

            return roots.Count == 1
                ? roots[0]
                : new AccessRuleGroupSnapshot(AccessRuleGroupOperator.Or, Array.Empty<AccessRuleSnapshot>(), roots);
        }

        private static AccessRuleGroupSnapshot FromGroup(AccessRuleGroupView g)
        {
            if (!g.IsEnabled)
            {
                return null;
            }

            var rules = g.Rules.Where(r => r.IsEnabled && Enum.TryParse(r.Type, true, out AccessRuleType _))
                .Select(r => new AccessRuleSnapshot(Enum.Parse<AccessRuleType>(r.Type, true), r.Value)).ToList();
            var children = g.Groups.Select(FromGroup).Where(c => c != null).ToList();
            if (rules.Count + children.Count == 0)
            {
                return null;
            }

            var op = string.Equals(g.Operator, "AND", StringComparison.OrdinalIgnoreCase) ? AccessRuleGroupOperator.And : AccessRuleGroupOperator.Or;
            return new AccessRuleGroupSnapshot(op, rules, children);
        }
    }
}
