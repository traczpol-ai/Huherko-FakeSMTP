using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Huherko.FakeSmtp.Server.Html
{
    /// <summary>
    /// Wynik sanitizacji HTML wiadomości.
    /// </summary>
    /// <param name="Html">HTML po sanitizacji.</param>
    /// <param name="Modified">true, gdy usunięto coś istotnego dla bezpieczeństwa (skrypt, ramkę, zdalny zasób, atrybut on*...).</param>
    /// <param name="Removed">Lista krótkich opisów usuniętych elementów (do testów i logów, bez treści wiadomości).</param>
    public sealed record MessageHtmlSanitizationResult(string Html, bool Modified, IReadOnlyList<string> Removed);

    /// <summary>
    /// Etap 10c (ADR-011, ADR-029): sanitizacja HTML wiadomości po stronie serwera. To druga warstwa obrony:
    /// pierwszą jest <c>&lt;iframe sandbox&gt;</c> bez <c>allow-scripts</c> i <c>allow-same-origin</c>
    /// oraz CSP wstrzykiwane do podglądu.
    ///
    /// Zasada: lista dozwolonych znaczników i atrybutów. Elementy aktywne (skrypty, ramki, wtyczki, media, SVG, MathML)
    /// są usuwane razem z treścią, formularze są rozpakowywane (zostaje treść, znika wysyłka), nieznane znaczniki są
    /// rozpakowywane. Atrybuty spoza listy (w tym wszystkie <c>on*</c>, <c>srcset</c>, <c>formaction</c>) są usuwane.
    /// Zasoby ładowane automatycznie (<c>img src</c>, <c>background</c>, <c>url()</c> w CSS) mogą wskazywać tylko
    /// na <c>data:image/...</c> albo na część tej samej wiadomości (<c>cid:</c> osadzone jako data: albo przepisane
    /// na adres API). Linki
    /// (<c>a href</c>) zostają, ale tylko ze schematami http, https, mailto i tel.
    /// </summary>
    public static class MessageHtmlSanitizer
    {
        private static readonly HashSet<string> AllowedTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "html", "head", "body", "title", "meta", "style",
            "a", "abbr", "acronym", "address", "area", "article", "aside", "b", "bdi", "bdo", "big", "blockquote", "br",
            "button", "caption", "center", "cite", "code", "col", "colgroup", "data", "dd", "del", "details", "dfn", "div",
            "dl", "dt", "em", "fieldset", "figcaption", "figure", "font", "footer", "h1", "h2", "h3", "h4", "h5", "h6",
            "header", "hgroup", "hr", "i", "img", "input", "ins", "kbd", "label", "legend", "li", "main", "map", "mark",
            "nav", "nobr", "ol", "optgroup", "option", "p", "picture", "pre", "q", "rp", "rt", "ruby", "s", "samp",
            "section", "select", "small", "span", "strike", "strong", "sub", "summary", "sup", "table", "tbody", "td",
            "textarea", "tfoot", "th", "thead", "time", "tr", "tt", "u", "ul", "var", "wbr",
        };

        /// <summary>Usuwane razem z zawartością.</summary>
        private static readonly HashSet<string> DroppedTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "script", "iframe", "frame", "frameset", "object", "embed", "applet", "param", "base", "link", "template",
            "svg", "math", "video", "audio", "source", "track", "canvas", "portal", "fencedframe", "noembed", "noframes",
            "xmp", "plaintext", "xml", "dialog", "slot",
        };

        /// <summary>Rozpakowywane z odnotowaniem modyfikacji (treść zostaje, element znika).</summary>
        private static readonly HashSet<string> NeutralisedContainerTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "form",
        };

        private static readonly HashSet<string> AllowedAttributes = new(StringComparer.OrdinalIgnoreCase)
        {
            "abbr", "align", "alt", "axis", "bgcolor", "border", "cellpadding", "cellspacing", "char", "charoff", "checked",
            "cite", "class", "clear", "color", "cols", "colspan", "compact", "coords", "datetime", "dir", "disabled", "face",
            "for", "frame", "headers", "height", "hidden", "hspace", "id", "label", "lang", "leftmargin", "marginheight",
            "marginwidth", "maxlength", "multiple", "name", "nowrap", "noshade", "open", "placeholder", "readonly", "rel",
            "reversed", "role", "rows", "rowspan", "rules", "scope", "selected", "shape", "size", "span", "start", "style",
            "summary", "tabindex", "target", "title", "topmargin", "type", "usemap", "valign", "value", "vspace", "width",
            // URL: sprawdzane osobno
            "href", "src", "background",
            // meta: sprawdzane osobno
            "content", "charset", "http-equiv", "media",
        };

        /// <summary>Atrybuty, których brak jest odnotowywany jako istotna modyfikacja (aktywne treści i zdalne zasoby).</summary>
        private static readonly HashSet<string> SecurityRelevantAttributes = new(StringComparer.OrdinalIgnoreCase)
        {
            "srcset", "lowsrc", "dynsrc", "formaction", "action", "poster", "ping", "xlink:href", "data", "codebase",
            "archive", "classid", "longdesc", "manifest", "profile", "srcdoc", "integrity", "imagesrcset",
        };

        private static readonly HashSet<string> SafeLinkSchemes = new(StringComparer.OrdinalIgnoreCase)
        {
            "http", "https", "mailto", "tel",
        };

        private static readonly Regex InternalPartUrl = new(
            @"^api/Messages/[0-9a-fA-F-]{36}/part/[^\s""'()<>?#\\]+/content$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex DataImageUrl = new(
            @"^data:image/(png|gif|jpeg|jpg|webp|bmp|avif|x-icon|vnd\.microsoft\.icon)[;,]",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex CssComment = new(@"/\*.*?(\*/|$)", RegexOptions.Singleline | RegexOptions.CultureInvariant);

        private static readonly Regex CssUrl = new(
            @"url\(\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^)""']*?))\s*\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex CssImport = new(@"@import\b[^;{}]*;?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex CssDangerousFunction = new(
            @"(?<![\w-])(-webkit-image-set|image-set|image|cross-fade|-webkit-cross-fade|src|expression|element)\s*\(|-moz-binding|behavior\s*:|javascript:",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex CssAnyResourceToken = new(
            @"url\(|@import|image-set\s*\(|(?<![\w-])src\s*\(|expression\s*\(|-moz-binding|behavior\s*:|javascript:",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex CssEscape = new(@"\\(?:(?<hex>[0-9a-fA-F]{1,6})\s?|(?<ch>[^\r\n\f0-9a-fA-F]))", RegexOptions.CultureInvariant);

        /// <summary>true dla typów obrazów, które wolno osadzić jako data: (bez SVG).</summary>
        public static bool IsEmbeddableImageType(string mimeType) =>
            mimeType != null && DataImageUrl.IsMatch($"data:{mimeType.Trim()};");

        /// <summary>
        /// Sanitizuje HTML. <paramref name="resolveCid"/> zamienia identyfikator <c>cid:</c> (bez prefiksu) na adres
        /// części wiadomości w API albo zwraca null, gdy części nie ma.
        /// </summary>
        public static MessageHtmlSanitizationResult Sanitize(string html, Func<string, string> resolveCid = null)
        {
            var removed = new List<string>();
            if (string.IsNullOrEmpty(html))
            {
                return new MessageHtmlSanitizationResult(html ?? "", false, removed);
            }

            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            SanitizeChildren(doc.DocumentNode, resolveCid, removed);

            return new MessageHtmlSanitizationResult(doc.DocumentNode.OuterHtml, removed.Count > 0, removed);
        }

        /// <summary>
        /// Przepisuje tylko <c>cid:</c> w <c>img src</c> na adresy części (zachowanie upstream), bez sanitizacji.
        /// Używane wyłącznie, gdy Administrator wyłączył sanitizację.
        /// </summary>
        public static string RewriteCidImagesOnly(string html, Func<string, string> resolveCid)
        {
            var doc = new HtmlDocument();
            doc.LoadHtml(html);
            var images = doc.DocumentNode.SelectNodes("//img[starts-with(@src, 'cid:')]");
            if (images != null)
            {
                foreach (var image in images)
                {
                    var cid = image.Attributes["src"].Value.Substring("cid:".Length);
                    image.Attributes["src"].Value = resolveCid?.Invoke(cid) ?? "about:blank";
                }
            }

            return doc.DocumentNode.OuterHtml;
        }

        private static void SanitizeChildren(HtmlNode parent, Func<string, string> resolveCid, List<string> removed)
        {
            // Kopia listy, bo węzły są usuwane i rozpakowywane w trakcie.
            foreach (var node in parent.ChildNodes.ToList())
            {
                switch (node.NodeType)
                {
                    case HtmlNodeType.Comment:
                        // Komentarze (w tym warunkowe [if mso]) nic nie renderują, a różnice parserów przy komentarzach
                        // to typowa droga mXSS, więc usuwamy je bez odnotowywania.
                        node.Remove();
                        break;

                    case HtmlNodeType.Element:
                        SanitizeElement(node, resolveCid, removed);
                        break;

                    case HtmlNodeType.Text:
                        // S11-001: HtmlAgilityPack keeps "<% ... %>" (server-side code) as text, but a browser parses the markup inside
                        // it. A text node may therefore never contain a raw "<" (the escaped form renders the same).
                        if (node is HtmlTextNode text && text.Text != null && text.Text.Contains('<'))
                        {
                            text.Text = text.Text.Replace("<", "&lt;");
                        }

                        break;
                }
            }
        }

        private static void SanitizeElement(HtmlNode node, Func<string, string> resolveCid, List<string> removed)
        {
            string name = node.Name;

            if (DroppedTags.Contains(name) || name.Contains(':') && IsDangerousPrefixed(name))
            {
                removed.Add($"<{name}>");
                node.Remove();
                return;
            }

            if (name.Equals("meta", StringComparison.OrdinalIgnoreCase) && !IsSafeMeta(node))
            {
                removed.Add("<meta http-equiv>");
                node.Remove();
                return;
            }

            if (!AllowedTags.Contains(name))
            {
                if (NeutralisedContainerTags.Contains(name))
                {
                    removed.Add($"<{name}>");
                }

                SanitizeChildren(node, resolveCid, removed);
                Unwrap(node);
                return;
            }

            SanitizeAttributes(node, resolveCid, removed);

            if (name.Equals("style", StringComparison.OrdinalIgnoreCase))
            {
                string css = node.InnerText;
                string sanitized = SanitizeCss(css, resolveCid, removed, "<style>");
                if (sanitized != css)
                {
                    node.RemoveAllChildren();
                    // "</" w CSS nie jest potrzebne, a mogłoby zamknąć element w innym parserze niż HtmlAgilityPack.
                    node.AppendChild(node.OwnerDocument.CreateTextNode(sanitized.Replace("</", "<\\/")));
                }
                else if (css.Contains("</", StringComparison.Ordinal))
                {
                    node.RemoveAllChildren();
                    node.AppendChild(node.OwnerDocument.CreateTextNode(css.Replace("</", "<\\/")));
                }

                return;
            }

            SanitizeChildren(node, resolveCid, removed);
        }

        private static bool IsDangerousPrefixed(string name)
        {
            // Np. <svg:script>, <x:iframe> z dokumentów XHTML/Office.
            string local = name.Substring(name.LastIndexOf(':') + 1);
            return DroppedTags.Contains(local);
        }

        private static bool IsSafeMeta(HtmlNode node)
        {
            // S11-002: a browser uses the FIRST of two duplicated attributes, HtmlAgilityPack returns the last one, so all must be safe.
            return node.Attributes
                .Where(a => a.Name.Equals("http-equiv", StringComparison.OrdinalIgnoreCase))
                .Select(a => DecodeAttributeValue(a.Value).Trim())
                .All(value => value.Equals("content-type", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("x-ua-compatible", StringComparison.OrdinalIgnoreCase));
        }

        private static readonly Regex CharacterReference = new(
            @"&(?:\#[xX](?<hex>[0-9a-fA-F]+);?|\#(?<dec>[0-9]+);?|(?<name>[A-Za-z][A-Za-z0-9]*);|(?<legacy>amp|lt|gt|quot|AMP|LT|GT|QUOT)(?![=A-Za-z0-9]))",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// Decodes the character references of an attribute the way a browser does for numeric references (with or without the
        /// semicolon) and HTML 4 names. A name that is not known here stays as literal text; callers write the decoded value back
        /// with <see cref="SetDecodedValue"/>, so a browser cannot decode more than what was checked (S11-001, e.g. <c>&amp;colon;</c>).
        /// </summary>
        private static string DecodeAttributeValue(string value)
        {
            if (string.IsNullOrEmpty(value) || !value.Contains('&'))
            {
                return value ?? "";
            }

            return CharacterReference.Replace(value, m =>
            {
                bool hex = m.Groups["hex"].Success;
                if (hex || m.Groups["dec"].Success)
                {
                    string digits = hex ? m.Groups["hex"].Value : m.Groups["dec"].Value;
                    if (!int.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out int codePoint)
                        || codePoint <= 0 || codePoint > 0x10FFFF || (codePoint >= 0xD800 && codePoint <= 0xDFFF))
                    {
                        return "\uFFFD";
                    }

                    return char.ConvertFromUtf32(codePoint);
                }

                return m.Groups["legacy"].Success
                    ? System.Net.WebUtility.HtmlDecode("&" + m.Groups["legacy"].Value.ToLowerInvariant() + ";")
                    : System.Net.WebUtility.HtmlDecode(m.Value);
            });
        }

        /// <summary>Writes a decoded value so that every parser reads exactly this value (always quoted, "&amp;" escaped).</summary>
        private static void SetDecodedValue(HtmlAttribute attribute, string value)
        {
            attribute.QuoteType = AttributeValueQuote.DoubleQuote;
            attribute.Value = value.Replace("&", "&amp;").Replace("\"", "&quot;");
        }

        private static void Unwrap(HtmlNode node)
        {
            var parent = node.ParentNode;
            if (parent == null)
            {
                return;
            }

            foreach (var child in node.ChildNodes.ToList())
            {
                parent.InsertBefore(child, node);
            }

            node.Remove();
        }

        private static void SanitizeAttributes(HtmlNode node, Func<string, string> resolveCid, List<string> removed)
        {
            foreach (var attribute in node.Attributes.ToList())
            {
                string attrName = attribute.Name;
                bool allowed = AllowedAttributes.Contains(attrName)
                    || attrName.StartsWith("aria-", StringComparison.OrdinalIgnoreCase)
                    || attrName.StartsWith("data-", StringComparison.OrdinalIgnoreCase);

                if (!allowed)
                {
                    if (attrName.StartsWith("on", StringComparison.OrdinalIgnoreCase) || SecurityRelevantAttributes.Contains(attrName))
                    {
                        removed.Add($"{node.Name}@{attrName}");
                    }

                    attribute.Remove();
                    continue;
                }

                string value = DecodeAttributeValue(attribute.Value);

                switch (attrName.ToLowerInvariant())
                {
                    case "href":
                        if (!IsSafeLink(value))
                        {
                            removed.Add($"{node.Name}@href");
                            attribute.Remove();
                        }
                        else if (value.Contains('&'))
                        {
                            SetDecodedValue(attribute, value);
                        }

                        break;

                    case "src":
                    case "background":
                        if (!node.Name.Equals("img", StringComparison.OrdinalIgnoreCase) && attrName.Equals("src", StringComparison.OrdinalIgnoreCase))
                        {
                            // src tylko na img (input type=image, picture>source itd. odpadają).
                            removed.Add($"{node.Name}@src");
                            attribute.Remove();
                            break;
                        }

                        var resource = ResolveResource(value, resolveCid);
                        if (resource == null)
                        {
                            removed.Add($"{node.Name}@{attrName}");
                            attribute.Remove();
                        }
                        else if (resource != value || value.Contains('&'))
                        {
                            SetDecodedValue(attribute, resource);
                        }

                        break;

                    case "style":
                        string css = SanitizeCss(value, resolveCid, removed, $"{node.Name}@style");
                        if (css != value && string.IsNullOrWhiteSpace(css))
                        {
                            attribute.Remove();
                        }
                        else if (css != value || value.Contains('&'))
                        {
                            SetDecodedValue(attribute, css);
                        }

                        break;

                    case "target":
                        // Ramki nazwane są usuwane, więc zostaje tylko otwieranie w nowej karcie.
                        if (!value.Equals("_blank", StringComparison.OrdinalIgnoreCase))
                        {
                            attribute.Value = "_blank";
                        }

                        break;

                    case "content":
                    case "charset":
                    case "http-equiv":
                        if (!node.Name.Equals("meta", StringComparison.OrdinalIgnoreCase))
                        {
                            attribute.Remove();
                        }

                        break;
                }
            }
        }

        private static string StripUrlNoise(string value)
        {
            // Przeglądarki ignorują białe znaki i znaki sterujące na początku oraz tab/LF/CR w środku adresu.
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (c == '\t' || c == '\n' || c == '\r')
                {
                    continue;
                }

                sb.Append(c);
            }

            return sb.ToString().Trim('\0', ' ', '\f', '\v', '\u00a0').TrimStart(Enumerable.Range(0, 0x21).Select(i => (char)i).ToArray());
        }

        private static string GetScheme(string url)
        {
            int colon = url.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }

            int firstDelimiter = url.IndexOfAny(new[] { '/', '?', '#' });
            if (firstDelimiter >= 0 && firstDelimiter < colon)
            {
                return null;
            }

            string scheme = url.Substring(0, colon);
            return Regex.IsMatch(scheme, "^[a-zA-Z][a-zA-Z0-9+.-]*$") ? scheme : "invalid";
        }

        private static bool IsSafeLink(string rawValue)
        {
            string url = StripUrlNoise(rawValue);
            if (url.Length == 0 || url.StartsWith("#", StringComparison.Ordinal))
            {
                return true;
            }

            string scheme = GetScheme(url);
            return scheme == null || SafeLinkSchemes.Contains(scheme);
        }

        /// <summary>
        /// Zwraca dozwolony adres zasobu ładowanego automatycznie (po przepisaniu cid:) albo null.
        /// </summary>
        private static string ResolveResource(string rawValue, Func<string, string> resolveCid)
        {
            string url = StripUrlNoise(rawValue);

            if (url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
            {
                string resolved = resolveCid?.Invoke(url.Substring("cid:".Length));
                return resolved != null && (InternalPartUrl.IsMatch(resolved) || DataImageUrl.IsMatch(resolved)) ? resolved : null;
            }

            if (InternalPartUrl.IsMatch(url) || DataImageUrl.IsMatch(url))
            {
                return rawValue == url ? rawValue : url;
            }

            return null;
        }

        /// <summary>
        /// Sanitizuje CSS (element style albo atrybut style): usuwa @import, zewnętrzne url(), image-set() i inne
        /// konstrukcje ładujące zasoby lub wykonujące kod. CSS z sekwencjami ucieczki, które po zdekodowaniu dają
        /// takie konstrukcje, jest usuwany w całości.
        /// </summary>
        internal static string SanitizeCss(string css, Func<string, string> resolveCid, List<string> removed, string where)
        {
            if (string.IsNullOrEmpty(css))
            {
                return css;
            }

            // Komentarz zastępujemy spacją, żeby "u/**/rl(" nie skleiło się w "url(".
            string result = CssComment.Replace(css, " ");

            if (result.Contains('\\'))
            {
                string decoded = DecodeCssEscapes(result);
                if (decoded != result && CssAnyResourceToken.IsMatch(decoded))
                {
                    // Sekwencje ucieczki przy url()/@import itp. (np. "\75rl(" albo "url(\68ttp://...)"):
                    // nie próbujemy ich naprawiać, cały CSS odpada.
                    removed.Add($"{where}: escaped css");
                    return "";
                }
            }

            result = CssImport.Replace(result, m =>
            {
                removed.Add($"{where}: @import");
                return "";
            });

            // S11-003: browsers close an unterminated string or url( at the end of the style sheet and load the address,
            // so any url( that is not a complete, checked token drops the whole CSS.
            if (HasIncompleteUrl(result))
            {
                removed.Add($"{where}: unterminated url()");
                return "";
            }

            result = CssUrl.Replace(result, m =>
            {
                string target = m.Groups["v"].Value.Trim();
                string resource = ResolveResource(target, resolveCid);
                if (resource == null)
                {
                    removed.Add($"{where}: url()");
                    return "none";
                }

                return resource == target ? m.Value : $"url(\"{resource}\")";
            });

            result = RemoveDangerousFunctions(result, removed, where);

            return result;
        }

        private static bool HasIncompleteUrl(string css)
        {
            for (int at = css.IndexOf("url(", StringComparison.OrdinalIgnoreCase); at >= 0;)
            {
                Match match = CssUrl.Match(css, at);
                if (!match.Success || match.Index != at)
                {
                    return true;
                }

                at = css.IndexOf("url(", at + match.Length, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        /// <summary>
        /// Zastępuje image-set(), expression() itp. razem z argumentami (do pasującego nawiasu) słowem "none",
        /// a -moz-binding, behavior: i javascript: słowem "x-removed".
        /// </summary>
        private static string RemoveDangerousFunctions(string css, List<string> removed, string where)
        {
            var sb = new StringBuilder(css.Length);
            int position = 0;
            for (var m = CssDangerousFunction.Match(css); m.Success; m = CssDangerousFunction.Match(css, position))
            {
                sb.Append(css, position, m.Index - position);
                removed.Add($"{where}: {m.Value.TrimEnd('(', ' ', ':')}");

                if (!m.Value.EndsWith("(", StringComparison.Ordinal))
                {
                    sb.Append("x-removed");
                    position = m.Index + m.Length;
                    continue;
                }

                int depth = 1;
                int i = m.Index + m.Length;
                char quote = '\0';
                for (; i < css.Length && depth > 0; i++)
                {
                    char c = css[i];
                    if (quote != '\0')
                    {
                        if (c == quote) quote = '\0';
                    }
                    else if (c == '"' || c == '\'') quote = c;
                    else if (c == '(') depth++;
                    else if (c == ')') depth--;
                }

                sb.Append("none");
                position = i;
            }

            sb.Append(css, position, css.Length - position);
            return sb.ToString();
        }

        private static string DecodeCssEscapes(string css)
        {
            return CssEscape.Replace(css, m =>
            {
                if (m.Groups["hex"].Success)
                {
                    int codePoint = int.Parse(m.Groups["hex"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    if (codePoint == 0 || codePoint > 0x10FFFF || (codePoint >= 0xD800 && codePoint <= 0xDFFF))
                    {
                        return "\uFFFD";
                    }

                    return char.ConvertFromUtf32(codePoint);
                }

                return m.Groups["ch"].Value;
            });
        }
    }
}
