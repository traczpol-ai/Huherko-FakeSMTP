using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;

namespace Huherko.FakeSmtp.Server.Html
{
    /// <summary>
    /// Etap 10c (ADR-011, ADR-029): nagłówki dla odpowiedzi z niezaufaną treścią wiadomości.
    /// </summary>
    public static class ContentSecurityHeaders
    {
        /// <summary>
        /// CSP dla HTML wiadomości i części otwieranych bezpośrednio w przeglądarce: bez skryptów, ramek, formularzy
        /// i zdalnych zasobów; obrazy tylko z tego serwera albo data:. <c>sandbox</c> nadaje dokumentowi nieprzezroczyste
        /// pochodzenie (brak dostępu do ciasteczek i API aplikacji), <c>frame-ancestors 'self'</c> pozwala osadzić go
        /// tylko w Huherko FakeSMTP.
        /// </summary>
        public const string UntrustedContentPolicy =
            "default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; font-src 'self' data:; " +
            "frame-src 'none'; form-action 'none'; base-uri 'none'; frame-ancestors 'self'; sandbox";

        /// <summary>Nagłówek ustawiany przez API, gdy HTML przeszedł sanitizację serwera.</summary>
        public const string SanitizedHeader = "X-FakeSmtp-Html-Sanitized";

        /// <summary>Nagłówek ustawiany przez API, gdy sanitizacja coś usunęła (dla ostrzeżenia w UI).</summary>
        public const string ModifiedHeader = "X-FakeSmtp-Html-Modified";

        /// <summary>
        /// Typy, które wolno wyświetlić w przeglądarce (Content-Disposition: inline) przy <c>download=false</c>.
        /// Wszystko inne jest wysyłane jako załącznik. text/html i image/svg+xml są dozwolone tylko z CSP z sandbox.
        /// </summary>
        private static readonly HashSet<string> InlineTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "image/png", "image/jpeg", "image/jpg", "image/pjpeg", "image/gif", "image/webp", "image/bmp", "image/avif",
            "image/x-icon", "image/vnd.microsoft.icon", "image/svg+xml", "application/pdf", "text/plain", "text/html",
        };

        public static bool MayBeShownInline(string mimeType) => mimeType != null && InlineTypes.Contains(mimeType.Trim());

        /// <summary>
        /// Wbudowana przeglądarka PDF nie działa w dokumencie z CSP sandbox, a PDF nie wykonuje HTML ani skryptów
        /// strony, więc dostaje tylko nosniff.
        /// </summary>
        public static bool NeedsContentPolicy(string mimeType) =>
            !string.Equals(mimeType?.Trim(), "application/pdf", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Security audit 2026-12: the attachment name comes from the sender. Path separators, control characters and characters
        /// that are illegal in Windows file names are removed so that a name such as <c>..\..\evil.exe</c> cannot be saved
        /// outside the download folder by a client that trusts the header.
        /// </summary>
        public static string SafeDownloadName(string name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return fallback;
            }

            int cut = name.LastIndexOfAny(new[] { '/', '\\' });
            if (cut >= 0)
            {
                name = name.Substring(cut + 1);
            }

            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
            {
                sb.Append(char.IsControl(c) || c == '"' || c == ':' || c == '<' || c == '>' || c == '|' || c == '*' || c == '?' ? '_' : c);
            }

            string result = sb.ToString().Trim().TrimEnd('.', ' ');
            if (result.Length > 200)
            {
                result = result.Substring(0, 200);
            }

            return result.Length == 0 || result.Trim('.').Length == 0 ? fallback : result;
        }

        public static void ApplyNoSniff(HttpResponse response)
        {
            if (response != null)
            {
                response.Headers["X-Content-Type-Options"] = "nosniff";
            }
        }

        public static void ApplyUntrustedContentPolicy(HttpResponse response)
        {
            if (response == null)
            {
                return;
            }

            response.Headers["Content-Security-Policy"] = UntrustedContentPolicy;
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "no-referrer";
        }
    }
}
