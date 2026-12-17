using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Huherko.FakeSmtp.Server.MailRules
{
    /// <summary>Pole wiadomości, do którego odnosi się warunek reguły (ADR-060).</summary>
    public enum MailRuleField
    {
        Sender,
        Recipient,
        SenderDomain,
        Subject,
        Body,
    }

    public enum MailRuleOperator
    {
        Contains,
        Equals,
        StartsWith,
        EndsWith,
    }

    public enum MailRuleActionType
    {
        MoveToFolder,
        CopyToFolder,
        MarkRead,
        MarkImportant,
        SetCategory,
        DeleteFromMyMailbox,
    }

    /// <summary>Warunek w postaci tekstowej, tak jak go widzi API i zapisuje baza.</summary>
    public sealed class MailRuleCondition
    {
        public string Field { get; set; }
        public string Operator { get; set; }
        public string Value { get; set; }
    }

    /// <summary>Akcja reguły: <see cref="Folder"/> to ścieżka folderu użytkownika, <see cref="Category"/> nazwa kategorii.</summary>
    public sealed class MailRuleAction
    {
        public string Type { get; set; }
        public string Folder { get; set; }
        public string Category { get; set; }
    }

    /// <summary>Dane wiadomości, na których działają warunki; wszystko porównywane bez względu na wielkość liter.</summary>
    public sealed class MailRuleFacts
    {
        private static readonly Regex AddressPattern = new Regex(@"[^\s<>""',;()\[\]]+@[^\s<>""',;()\[\]]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public string SenderText { get; init; } = string.Empty;
        public string SenderAddress { get; init; } = string.Empty;
        public string SenderDomain { get; init; } = string.Empty;
        public IReadOnlyList<string> Recipients { get; init; } = Array.Empty<string>();
        public string Subject { get; init; } = string.Empty;
        public string Body { get; init; } = string.Empty;

        public static IReadOnlyList<string> ExtractAddresses(string text) =>
            string.IsNullOrWhiteSpace(text)
                ? Array.Empty<string>()
                : AddressPattern.Matches(text).Select(m => m.Value.Trim('.').ToLowerInvariant()).Distinct().ToList();

        /// <summary>
        /// Jak <see cref="From(string,string,string,string,string)"/>, ale adresy z koperty (<paramref name="to"/>) trafiają do faktów tylko wtedy,
        /// gdy principal może je widzieć (RA-001..RA-003): ukryci odbiorcy (BCC) nie mogą ani wyciec w szkicu reguły, ani być odgadywani regułą.
        /// </summary>
        public static MailRuleFacts From(string from, string to, string headerRecipients, string subject, string body,
            Huherko.FakeSmtp.Server.Acl.AccessPrincipal principal)
        {
            if (principal == null || principal.CanViewAllRecipients)
            {
                return From(from, to, headerRecipients, subject, body);
            }

            string visibleEnvelope = string.Join(", ", Huherko.FakeSmtp.Server.Acl.RecipientVisibility.Filter(ExtractAddresses(to), principal, headerRecipients));
            return From(from, visibleEnvelope, headerRecipients, subject, body);
        }

        /// <summary>Odbiorcy widoczni w nagłówkach (<c>To</c> i pochodne), bez ukrytych odbiorców (BCC) z koperty.</summary>
        public static MailRuleFacts From(string from, string to, string headerRecipients, string subject, string body)
        {
            IReadOnlyList<string> senders = ExtractAddresses(from);
            string address = senders.Count > 0 ? senders[0] : (from ?? string.Empty).Trim().ToLowerInvariant();
            int at = address.LastIndexOf('@');
            return new MailRuleFacts
            {
                SenderText = (from ?? string.Empty).Trim().ToLowerInvariant(),
                SenderAddress = address,
                SenderDomain = at >= 0 ? address[(at + 1)..] : string.Empty,
                Recipients = ExtractAddresses(to).Concat(ExtractAddresses(headerRecipients)).Distinct().ToList(),
                Subject = (subject ?? string.Empty).Trim().ToLowerInvariant(),
                Body = (body ?? string.Empty).ToLowerInvariant(),
            };
        }
    }

    /// <summary>Czysta logika dopasowania, bez dostępu do bazy (łatwa do przetestowania).</summary>
    public static class MailRuleMatcher
    {
        public static bool TryParse(MailRuleCondition condition, out MailRuleField field, out MailRuleOperator op)
        {
            field = default;
            op = default;
            return condition != null
                && Enum.TryParse(condition.Field, true, out field) && Enum.IsDefined(field)
                && Enum.TryParse(condition.Operator, true, out op) && Enum.IsDefined(op);
        }

        public static bool Matches(MailRuleCondition condition, MailRuleFacts facts)
        {
            if (!TryParse(condition, out MailRuleField field, out MailRuleOperator op) || string.IsNullOrWhiteSpace(condition.Value))
            {
                return false;
            }

            string value = condition.Value.Trim().ToLowerInvariant();
            switch (field)
            {
                case MailRuleField.Sender:
                    return Compare(facts.SenderAddress, op, value) || Compare(facts.SenderText, op, value);
                case MailRuleField.SenderDomain:
                    return Compare(facts.SenderDomain, op, value.TrimStart('@'));
                case MailRuleField.Recipient:
                    return facts.Recipients.Any(r => Compare(r, op, value));
                case MailRuleField.Subject:
                    return Compare(facts.Subject, op, value);
                default:
                    return Compare(facts.Body, op, value);
            }
        }

        public static bool Matches(IReadOnlyList<MailRuleCondition> conditions, bool matchAll, MailRuleFacts facts)
        {
            if (conditions == null || conditions.Count == 0)
            {
                return false;
            }

            return matchAll ? conditions.All(c => Matches(c, facts)) : conditions.Any(c => Matches(c, facts));
        }

        private static bool Compare(string text, MailRuleOperator op, string value)
        {
            if (text == null)
            {
                return false;
            }

            switch (op)
            {
                case MailRuleOperator.Equals:
                    return string.Equals(text, value, StringComparison.Ordinal);
                case MailRuleOperator.StartsWith:
                    return text.StartsWith(value, StringComparison.Ordinal);
                case MailRuleOperator.EndsWith:
                    return text.EndsWith(value, StringComparison.Ordinal);
                default:
                    return text.Contains(value, StringComparison.Ordinal);
            }
        }
    }
}
