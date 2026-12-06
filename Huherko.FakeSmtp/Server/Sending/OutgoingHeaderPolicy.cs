using System;
using System.Collections.Generic;
using System.Linq;

namespace Huherko.FakeSmtp.Server.Sending
{
    /// <summary>
    /// ADR-049 (pomysł z upstream smtp4dev PR #2103, własna implementacja): własne nagłówki w
    /// <c>POST /api/messages/send</c>. Nagłówki, które opisują nadawcę, adresatów albo strukturę MIME, ustawia
    /// wyłącznie serwer z parametrów wywołania, więc nie można ich podać jako własnych. Dzięki temu reguły relay
    /// (ADR-048) widzą tego samego nadawcę, który trafi do nagłówka From.
    /// </summary>
    public static class OutgoingHeaderPolicy
    {
        public const int MaxHeaders = 50;
        public const int MaxNameLength = 76;
        public const int MaxValueLength = 998;

        /// <summary>Nagłówki zastrzeżone (porównanie bez rozróżniania wielkości liter).</summary>
        public static readonly IReadOnlySet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Nadawca i adresaci: z parametrów from/to/cc/bcc.
            "From", "Sender", "To", "Cc", "Bcc", "Resent-From", "Resent-Sender", "Resent-To", "Resent-Cc", "Resent-Bcc",
            "Resent-Date", "Resent-Message-ID", "Return-Path", "Delivered-To", "X-Original-To",
            // Ustawia serwer.
            "Subject", "Message-ID", "Date", "MIME-Version",
            // Ślad transportu: reguły relay i ACL czytają z niego serwery pośrednie.
            "Received", "Received-SPF", "Authentication-Results", "ARC-Seal", "ARC-Message-Signature", "ARC-Authentication-Results",
            "DKIM-Signature",
        };

        public sealed record ParsedHeader(string Name, string Value);

        /// <summary>
        /// Sprawdza nagłówki w postaci <c>Nazwa: wartość</c>. Zwraca listę błędów (pusta = poprawne) i nagłówki do dodania.
        /// </summary>
        public static IReadOnlyList<string> TryParse(IEnumerable<string> rawHeaders, out IReadOnlyList<ParsedHeader> headers)
        {
            var errors = new List<string>();
            var parsed = new List<ParsedHeader>();
            headers = parsed;

            var items = (rawHeaders ?? Enumerable.Empty<string>()).Where(h => !string.IsNullOrWhiteSpace(h)).ToList();
            if (items.Count > MaxHeaders)
            {
                errors.Add($"At most {MaxHeaders} custom headers are allowed.");
                return errors;
            }

            foreach (string raw in items)
            {
                int colon = raw.IndexOf(':');
                if (colon <= 0)
                {
                    errors.Add($"Header '{Shorten(raw)}' must have the form 'Name: value'.");
                    continue;
                }

                string name = raw.Substring(0, colon).Trim();
                string value = raw.Substring(colon + 1).Trim();

                if (!IsValidName(name))
                {
                    errors.Add($"Header name '{Shorten(name)}' is not valid (printable ASCII without spaces or ':', at most {MaxNameLength} characters).");
                    continue;
                }

                if (ReservedNames.Contains(name) || name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Header '{name}' is set by the server and cannot be overridden. Use the raw EML endpoint (POST /api/messages/send/raw) to send a complete message.");
                    continue;
                }

                if (value.Length > MaxValueLength || value.Any(c => c == '\r' || c == '\n' || c == '\0'))
                {
                    errors.Add($"Header '{name}' has a value that is too long or contains line breaks.");
                    continue;
                }

                parsed.Add(new ParsedHeader(name, value));
            }

            return errors;
        }

        private static bool IsValidName(string name) =>
            name.Length > 0 && name.Length <= MaxNameLength && name.All(c => c > 32 && c < 127 && c != ':');

        private static string Shorten(string value) => value.Length > 40 ? value.Substring(0, 40) + "…" : value;
    }
}
