using System;
using System.Net;
using System.Text.RegularExpressions;

namespace Huherko.FakeSmtp.Server.Export.Pdf
{
    /// <summary>
    /// Turns an HTML message body into plain text for the PDF. Nothing in the HTML is executed or fetched: scripts, styles, comments and
    /// all tags are dropped, only visible text and basic line structure stay. Images and formatting are not reproduced.
    /// </summary>
    internal static class HtmlText
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;

        public static string ToText(string html)
        {
            if (string.IsNullOrEmpty(html))
            {
                return string.Empty;
            }

            try
            {
                string text = Regex.Replace(html, @"<!--.*?-->", " ", Options, Timeout);
                text = Regex.Replace(text, @"<(script|style|head|title|template|object|embed|iframe)\b.*?</\1\s*>", " ", Options, Timeout);
                text = Regex.Replace(text, @"<br\s*/?>|</(p|div|tr|table|h[1-6]|ul|ol|blockquote|pre)\s*>", "\n", Options, Timeout);
                text = Regex.Replace(text, @"<li\b[^>]*>", "\n• ", Options, Timeout);
                text = Regex.Replace(text, @"</t[dh]\s*>", "  ", Options, Timeout);
                text = Regex.Replace(text, @"<[^>]*>", string.Empty, Options, Timeout);
                text = WebUtility.HtmlDecode(text).Replace("\r\n", "\n").Replace('\r', '\n').Replace(' ', ' ');
                text = Regex.Replace(text, @"[ \t]+", " ", Options, Timeout);
                text = Regex.Replace(text, @" ?\n ?", "\n", Options, Timeout);
                text = Regex.Replace(text, @"\n{3,}", "\n\n", Options, Timeout);
                return text.Trim();
            }
            catch (RegexMatchTimeoutException)
            {
                return "(The HTML content could not be converted to text.)";
            }
        }
    }
}
