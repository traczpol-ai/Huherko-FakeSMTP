using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Huherko.FakeSmtp.Server.Acl
{
    public sealed record AccessExpressionError(int Position, string Message);

    /// <summary>Węzeł drzewa wyrażenia: liść <c>TYP = wartość</c> albo grupa AND/OR.</summary>
    public sealed class ExprNode
    {
        public string Type { get; init; }
        public string Value { get; init; }
        public bool IsAnd { get; init; }
        public List<ExprNode> Items { get; init; }

        public bool IsLeaf => Items == null;
    }

    /// <summary>Słownik pól wyrażenia: nazwy typów i normalizacja wartości (po stronie wywołującego).</summary>
    public interface IExprDictionary
    {
        IReadOnlyList<string> TypeNames { get; }

        /// <summary>Normalizuje wartość dla typu albo zwraca komunikat błędu. Wartości <c>$grupa</c> też przechodzą tędy.</summary>
        bool TryNormalize(string typeName, string raw, out string normalized, out string error);
    }

    public sealed class ExprLimits
    {
        public int MaxLength { get; init; } = 4000;
        public int MaxDepth { get; init; } = 8;
        public int MaxRules { get; init; } = 200;
    }

    /// <summary>
    /// ADR-054: wspólny, bezpieczny parser wyrażeń (reguły ACL i polityki relay). Rekurencyjny parser gramatyki
    /// <c>TYP = wartość</c> / <c>TYP IN $grupa</c> z AND, OR i nawiasami (AND wiąże mocniej). Nie wykonuje kodu,
    /// nie używa reflection ani kompilacji, ma limity długości, głębokości i liczby warunków.
    /// </summary>
    public static class ExpressionCore
    {
        public static (ExprNode Root, IReadOnlyList<AccessExpressionError> Errors) Parse(string text, IExprDictionary dictionary, ExprLimits limits = null)
        {
            limits ??= new ExprLimits();
            if (string.IsNullOrWhiteSpace(text))
            {
                return Fail(1, "The expression is empty.");
            }

            if (text.Length > limits.MaxLength)
            {
                return Fail(1, $"The expression is longer than {limits.MaxLength} characters.");
            }

            return new Parser(text, dictionary, limits).Run();
        }

        /// <summary>Wyrażenie jako tekst, który <see cref="Parse"/> odczyta do tego samego drzewa.</summary>
        public static string Format(ExprNode node, bool topLevel = true)
        {
            if (node.IsLeaf)
            {
                return $"{node.Type} = {Quote(node.Value)}";
            }

            string joined = string.Join(node.IsAnd ? " AND " : " OR ", node.Items.Select(i => Format(i, topLevel: false)));
            return !topLevel && node.Items.Count > 1 ? "(" + joined + ")" : joined;
        }

        private static string Quote(string value) => "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static (ExprNode, IReadOnlyList<AccessExpressionError>) Fail(int position, string message) =>
            (null, new[] { new AccessExpressionError(position, message) });

        private enum TokenKind { Word, Quoted, LParen, RParen, Equals, End }

        private readonly record struct Token(TokenKind Kind, string Text, int Position);

        private sealed class ParseException : Exception
        {
            public int Position { get; }

            public ParseException(int position, string message) : base(message) { Position = position; }
        }

        private sealed class Parser
        {
            private readonly string text;
            private readonly IExprDictionary dictionary;
            private readonly ExprLimits limits;
            private List<Token> tokens;
            private int index;
            private int ruleCount;

            public Parser(string text, IExprDictionary dictionary, ExprLimits limits)
            {
                this.text = text;
                this.dictionary = dictionary;
                this.limits = limits;
            }

            public (ExprNode, IReadOnlyList<AccessExpressionError>) Run()
            {
                try
                {
                    tokens = Tokenize(text);
                    ExprNode node = ParseOr(0);
                    if (Current.Kind != TokenKind.End)
                    {
                        throw new ParseException(Current.Position, Current.Kind == TokenKind.RParen
                            ? "Unmatched closing parenthesis."
                            : $"Unexpected '{Current.Text}'. Expected AND, OR or the end of the expression.");
                    }

                    return (node, Array.Empty<AccessExpressionError>());
                }
                catch (ParseException e)
                {
                    return Fail(e.Position, e.Message);
                }
            }

            private Token Current => tokens[index];

            private bool IsKeyword(string keyword) =>
                Current.Kind == TokenKind.Word && string.Equals(Current.Text, keyword, StringComparison.OrdinalIgnoreCase);

            private ExprNode ParseOr(int depth)
            {
                var items = new List<ExprNode> { ParseAnd(depth) };
                while (IsKeyword("OR"))
                {
                    index++;
                    items.Add(ParseAnd(depth));
                }

                return items.Count == 1 ? items[0] : new ExprNode { IsAnd = false, Items = items };
            }

            private ExprNode ParseAnd(int depth)
            {
                var items = new List<ExprNode> { ParseFactor(depth) };
                while (IsKeyword("AND"))
                {
                    index++;
                    items.Add(ParseFactor(depth));
                }

                return items.Count == 1 ? items[0] : new ExprNode { IsAnd = true, Items = items };
            }

            private ExprNode ParseFactor(int depth)
            {
                Token t = Current;
                if (t.Kind == TokenKind.LParen)
                {
                    if (depth + 1 > limits.MaxDepth)
                    {
                        throw new ParseException(t.Position, $"Parentheses are nested deeper than {limits.MaxDepth} levels.");
                    }

                    index++;
                    ExprNode inner = ParseOr(depth + 1);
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
                        ? "The expression ends unexpectedly. Expected a condition such as TYPE = value."
                        : $"Unexpected '{t.Text}'. Expected a condition or an opening parenthesis.");
                }

                if (IsKeyword("NOT"))
                {
                    throw new ParseException(t.Position, "NOT is not supported. Conditions only select what matches; express exclusions with a separate earlier rule or by not listing the value.");
                }

                if (IsKeyword("AND") || IsKeyword("OR") || IsKeyword("IN"))
                {
                    throw new ParseException(t.Position, $"Unexpected {t.Text.ToUpperInvariant()}. Expected a condition.");
                }

                string typeName = dictionary.TypeNames.FirstOrDefault(n => string.Equals(n, t.Text, StringComparison.OrdinalIgnoreCase));
                if (typeName == null)
                {
                    throw new ParseException(t.Position, $"Unknown field '{t.Text}'. Allowed: {string.Join(", ", dictionary.TypeNames)}.");
                }

                index++;
                bool isIn = IsKeyword("IN");
                if (Current.Kind != TokenKind.Equals && !isIn)
                {
                    throw new ParseException(Current.Position, $"Expected '=' or IN after {typeName}.");
                }

                index++;
                Token v = Current;
                if (v.Kind != TokenKind.Word && v.Kind != TokenKind.Quoted)
                {
                    throw new ParseException(v.Position, $"Expected a value after '{typeName} {(isIn ? "IN" : "=")}'.");
                }

                index++;

                // "TYPE IN nazwa" to skrót od odwołania do grupy obiektów: "TYPE = $nazwa".
                string raw = isIn && !v.Text.TrimStart().StartsWith('$') ? "$" + v.Text : v.Text;
                if (!dictionary.TryNormalize(typeName, raw, out string normalized, out string error))
                {
                    throw new ParseException(v.Position, error);
                }

                if (++ruleCount > limits.MaxRules)
                {
                    throw new ParseException(t.Position, $"The expression has more than {limits.MaxRules} conditions.");
                }

                return new ExprNode { Type = typeName, Value = normalized };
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
