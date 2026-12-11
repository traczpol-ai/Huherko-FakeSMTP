using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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

    public sealed record AccessExpressionError(int Position, string Message);

    /// <summary>
    /// ADR-054: bezpieczny parser tekstowych wyrażeń reguł dostępu, np.
    /// <c>(RECIPIENT_EMAIL = "a@x.pl" OR SENDER_DOMAIN = x.pl) AND SOURCE_IP_SUBNET = 10.0.0.0/8</c>.
    /// Nie wykonuje żadnego kodu: to rekurencyjny parser gramatyki AND/OR/nawiasy z limitami długości, głębokości
    /// i liczby reguł, a wartości przechodzą przez <see cref="AccessRuleValueNormalizer"/> (jak reguły z formularza).
    /// Priorytet: AND wiąże mocniej niż OR. Negacja (NOT) nie jest wspierana przez model, więc jest odrzucana.
    /// </summary>
    public static class AccessExpression
    {
        public const int MaxLength = 4000;
        public const int MaxDepth = 8;
        public const int MaxRules = 200;

        public static AccessExpressionResult Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return Fail(1, "The expression is empty.");
            }

            if (text.Length > MaxLength)
            {
                return Fail(1, $"The expression is longer than {MaxLength} characters.");
            }

            var parser = new Parser(text);
            return parser.Run();
        }

        /// <summary>Zapisuje migawkę jako tekst, który <see cref="Parse"/> odczyta do równoważnego drzewa.</summary>
        public static string Format(AccessRuleGroupSnapshot group)
        {
            return FormatGroup(group, topLevel: true);
        }

        private static string FormatGroup(AccessRuleGroupSnapshot group, bool topLevel)
        {
            string op = group.Operator == AccessRuleGroupOperator.And ? " AND " : " OR ";
            var parts = new List<string>();
            foreach (var rule in group.Rules ?? Array.Empty<AccessRuleSnapshot>())
            {
                parts.Add($"{rule.Type} = {Quote(rule.Value)}");
            }

            foreach (var child in group.ChildGroups ?? Array.Empty<AccessRuleGroupSnapshot>())
            {
                parts.Add(FormatGroup(child, topLevel: false));
            }

            string joined = string.Join(op, parts);
            return !topLevel && parts.Count > 1 ? "(" + joined + ")" : joined;
        }

        private static string Quote(string value) => "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static AccessExpressionResult Fail(int position, string message) =>
            new AccessExpressionResult { Errors = new[] { new AccessExpressionError(position, message) } };

        private enum TokenKind { Word, Quoted, LParen, RParen, Equals, End }

        private readonly record struct Token(TokenKind Kind, string Text, int Position);

        private sealed class ParseException : Exception
        {
            public int Position { get; }

            public ParseException(int position, string message) : base(message) { Position = position; }
        }

        private sealed class Node
        {
            public AccessRuleGroupOperator Operator;
            public AccessRuleSnapshot Rule;
            public List<Node> Items;
        }

        private sealed class Parser
        {
            private readonly string text;
            private List<Token> tokens;
            private int index;
            private int ruleCount;

            public Parser(string text) { this.text = text; }

            public AccessExpressionResult Run()
            {
                try
                {
                    tokens = Tokenize(text);
                    Node node = ParseOr(0);
                    if (Current.Kind != TokenKind.End)
                    {
                        throw new ParseException(Current.Position, Current.Kind == TokenKind.RParen
                            ? "Unmatched closing parenthesis."
                            : $"Unexpected '{Current.Text}'. Expected AND, OR or the end of the expression.");
                    }

                    return new AccessExpressionResult { Root = ToSnapshot(node) };
                }
                catch (ParseException e)
                {
                    return Fail(e.Position, e.Message);
                }
            }

            private Token Current => tokens[index];

            private bool IsKeyword(string keyword) =>
                Current.Kind == TokenKind.Word && string.Equals(Current.Text, keyword, StringComparison.OrdinalIgnoreCase);

            private Node ParseOr(int depth)
            {
                var items = new List<Node> { ParseAnd(depth) };
                while (IsKeyword("OR"))
                {
                    index++;
                    items.Add(ParseAnd(depth));
                }

                return items.Count == 1 ? items[0] : new Node { Operator = AccessRuleGroupOperator.Or, Items = items };
            }

            private Node ParseAnd(int depth)
            {
                var items = new List<Node> { ParseFactor(depth) };
                while (IsKeyword("AND"))
                {
                    index++;
                    items.Add(ParseFactor(depth));
                }

                return items.Count == 1 ? items[0] : new Node { Operator = AccessRuleGroupOperator.And, Items = items };
            }

            private Node ParseFactor(int depth)
            {
                Token t = Current;
                if (t.Kind == TokenKind.LParen)
                {
                    if (depth + 1 > MaxDepth)
                    {
                        throw new ParseException(t.Position, $"Parentheses are nested deeper than {MaxDepth} levels.");
                    }

                    index++;
                    Node inner = ParseOr(depth + 1);
                    if (Current.Kind != TokenKind.RParen)
                    {
                        throw new ParseException(Current.Position, "Missing closing parenthesis.");
                    }

                    index++;
                    return inner;
                }

                if (t.Kind != TokenKind.Word)
                {
                    throw new ParseException(t.Position, t.Kind == TokenKind.End
                        ? "The expression ends unexpectedly. Expected a rule such as SOURCE_IP = 10.0.0.1."
                        : $"Unexpected '{t.Text}'. Expected a rule or an opening parenthesis.");
                }

                if (IsKeyword("NOT"))
                {
                    throw new ParseException(t.Position, "NOT is not supported. Access rules only grant access; express exclusions by not listing the value.");
                }

                if (IsKeyword("AND") || IsKeyword("OR"))
                {
                    throw new ParseException(t.Position, $"Unexpected {t.Text.ToUpperInvariant()}. Expected a rule.");
                }

                string typeName = Enum.GetNames<AccessRuleType>().FirstOrDefault(n => string.Equals(n, t.Text, StringComparison.OrdinalIgnoreCase));
                if (typeName == null)
                {
                    throw new ParseException(t.Position, $"Unknown rule type '{t.Text}'. Allowed: {string.Join(", ", Enum.GetNames<AccessRuleType>())}.");
                }

                AccessRuleType type = Enum.Parse<AccessRuleType>(typeName);
                index++;
                if (Current.Kind != TokenKind.Equals)
                {
                    throw new ParseException(Current.Position, $"Expected '=' after {type}.");
                }

                index++;
                Token v = Current;
                if (v.Kind != TokenKind.Word && v.Kind != TokenKind.Quoted)
                {
                    throw new ParseException(v.Position, $"Expected a value after '{type} ='.");
                }

                index++;
                if (!AccessRuleValueNormalizer.TryNormalize(type, v.Text, out string normalized, out string error))
                {
                    throw new ParseException(v.Position, error);
                }

                if (++ruleCount > MaxRules)
                {
                    throw new ParseException(t.Position, $"The expression has more than {MaxRules} rules.");
                }

                return new Node { Rule = new AccessRuleSnapshot(type, normalized) };
            }

            private static AccessRuleGroupSnapshot ToSnapshot(Node node)
            {
                if (node.Rule != null)
                {
                    return new AccessRuleGroupSnapshot(AccessRuleGroupOperator.Or, new[] { node.Rule }, Array.Empty<AccessRuleGroupSnapshot>());
                }

                var rules = new List<AccessRuleSnapshot>();
                var children = new List<AccessRuleGroupSnapshot>();
                Flatten(node, node.Operator, rules, children);
                return new AccessRuleGroupSnapshot(node.Operator, rules, children);
            }

            private static void Flatten(Node node, AccessRuleGroupOperator op, List<AccessRuleSnapshot> rules, List<AccessRuleGroupSnapshot> children)
            {
                foreach (Node item in node.Items)
                {
                    if (item.Rule != null)
                    {
                        rules.Add(item.Rule);
                    }
                    else if (item.Operator == op)
                    {
                        Flatten(item, op, rules, children);
                    }
                    else
                    {
                        children.Add(ToSnapshot(item));
                    }
                }
            }

            private static List<Token> Tokenize(string text)
            {
                var list = new List<Token>();
                int i = 0;
                while (i < text.Length)
                {
                    char c = text[i];
                    if (char.IsWhiteSpace(c)) { i++; continue; }
                    if (c == '(') { list.Add(new Token(TokenKind.LParen, "(", i + 1)); i++; continue; }
                    if (c == ')') { list.Add(new Token(TokenKind.RParen, ")", i + 1)); i++; continue; }
                    if (c == '=') { list.Add(new Token(TokenKind.Equals, "=", i + 1)); i++; continue; }
                    if (c == '"')
                    {
                        int start = i + 1;
                        var sb = new StringBuilder();
                        i++;
                        bool closed = false;
                        while (i < text.Length)
                        {
                            if (text[i] == '\\' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\'))
                            {
                                sb.Append(text[i + 1]);
                                i += 2;
                            }
                            else if (text[i] == '"')
                            {
                                closed = true;
                                i++;
                                break;
                            }
                            else
                            {
                                sb.Append(text[i++]);
                            }
                        }

                        if (!closed)
                        {
                            throw new ParseException(start, "Unterminated quoted value.");
                        }

                        list.Add(new Token(TokenKind.Quoted, sb.ToString(), start));
                        continue;
                    }

                    int s = i;
                    while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '(' && text[i] != ')' && text[i] != '=' && text[i] != '"')
                    {
                        i++;
                    }

                    list.Add(new Token(TokenKind.Word, text.Substring(s, i - s), s + 1));
                }

                list.Add(new Token(TokenKind.End, "end of the expression", text.Length + 1));
                return list;
            }
        }
    }
}
