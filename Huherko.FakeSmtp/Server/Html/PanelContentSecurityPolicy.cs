using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Huherko.FakeSmtp.Server.Html
{
    /// <summary>
    /// Security audit 2026-12 (SA-008): Content-Security-Policy of the panel (SPA, Wiki, API Browser). Enforced by default (RA-009):
    /// the browser blocks what the policy does not allow and reports it to <c>/csp-report</c> (written to the server log).
    /// Mode <c>ServerOptions:ContentSecurityPolicyMode</c>: <c>Enforce</c> (default), <c>ReportOnly</c> (blocks nothing, reports only) or <c>Off</c>.
    /// Message content endpoints set their own stricter, enforcing policy; the panel policy is not added to them.
    /// </summary>
    public static class PanelContentSecurityPolicy
    {
        public const string ReportPath = "/csp-report";

        /// <summary>Built from the resources the panel uses: own scripts and styles, blob workers (Ace editor, compatibility check),
        /// inline styles (Element Plus, Vue), images from data:/blob: URLs, the SignalR hub and the sandboxed same-origin preview frame.
        /// Images, styles and fonts may also come from http(s) hosts only because an administrator can switch off the HTML sanitiser for one message; the
        /// preview frame (srcdoc) inherits this policy and adds its own, so remote content shows there only when the sanitiser is off. Scripts, frames and
        /// connections stay limited to this origin.</summary>
        public const string Policy =
            "default-src 'self'; script-src 'self' blob:; worker-src 'self' blob:; style-src 'self' 'unsafe-inline' https: http:; " +
            "img-src 'self' data: blob: https: http:; font-src 'self' data: https: http:; connect-src 'self'; frame-src 'self' data: blob:; " +
            "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'; report-uri " + ReportPath;

        public const string ModeReportOnly = "ReportOnly";
        public const string ModeEnforce = "Enforce";
        public const string ModeOff = "Off";

        public static void Apply(HttpContext context, string mode)
        {
            string header = HeaderFor(mode);
            if (header == null || context == null)
            {
                return;
            }

            context.Response.OnStarting(() =>
            {
                AddUnlessContentPolicy(context.Response, header);
                return System.Threading.Tasks.Task.CompletedTask;
            });
        }

        /// <summary>Message content endpoints already carry their own enforcing policy (sandbox); the panel one is not stacked on it.</summary>
        public static void AddUnlessContentPolicy(HttpResponse response, string header)
        {
            if (!response.Headers.ContainsKey("Content-Security-Policy"))
            {
                response.Headers[header] = Policy;
            }
        }

        public static string HeaderFor(string mode)
        {
            if (string.Equals(mode, ModeOff, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return string.Equals(mode, ModeReportOnly, StringComparison.OrdinalIgnoreCase)
                ? "Content-Security-Policy-Report-Only"
                : "Content-Security-Policy"; // Enforce, empty and unknown values: the secure default
        }
    }

    /// <summary>Turns browser CSP reports into short sanitized log lines, once per distinct violation, with an overall cap.</summary>
    public sealed class CspViolationLog
    {
        public const int MaxBodyBytes = 16 * 1024;
        private const int MaxDistinct = 200;
        private const int MaxFieldLength = 200;

        private readonly HashSet<string> seen = new(StringComparer.Ordinal);

        /// <summary>The log line for a report, or null when the body is not a CSP report or the violation was logged already.</summary>
        public string Format(string body)
        {
            if (string.IsNullOrWhiteSpace(body) || body.Length > MaxBodyBytes)
            {
                return null;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("csp-report", out JsonElement legacy))
                {
                    root = legacy;
                }
                else if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].TryGetProperty("body", out JsonElement modern))
                {
                    root = modern;
                }

                string directive = Field(root, "effective-directive", "effectiveDirective", "violated-directive");
                string blocked = Field(root, "blocked-uri", "blockedURL");
                string source = Field(root, "source-file", "sourceFile");
                string document = Field(root, "document-uri", "documentURL");
                if (directive.Length == 0 && blocked.Length == 0)
                {
                    return null;
                }

                string key = directive + "|" + blocked + "|" + source;
                lock (seen)
                {
                    if (seen.Count >= MaxDistinct || !seen.Add(key))
                    {
                        return null;
                    }
                }

                return $"CSP violation: directive={directive} blocked={blocked} source={source} document={document}";
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string Field(JsonElement element, params string[] names)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            foreach (string name in names)
            {
                if (element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                {
                    return Clean(value.GetString());
                }
            }

            return string.Empty;
        }

        /// <summary>Removes control characters (no log forging) and shortens the value; query strings are cut to avoid logging tokens.</summary>
        public static string Clean(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            int query = value.IndexOf('?');
            if (query >= 0)
            {
                value = value.Substring(0, query);
            }

            var sb = new StringBuilder(Math.Min(value.Length, MaxFieldLength));
            foreach (char c in value)
            {
                if (sb.Length >= MaxFieldLength)
                {
                    break;
                }

                sb.Append(char.IsControl(c) ? '_' : c);
            }

            return sb.ToString();
        }
    }
}
