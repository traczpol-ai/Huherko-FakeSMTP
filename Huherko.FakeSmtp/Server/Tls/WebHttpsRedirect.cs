using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;

namespace Huherko.FakeSmtp.Server.Tls
{
    /// <summary>
    /// ADR-052: przekierowanie HTTP na HTTPS dla panelu WWW (<c>ServerOptions:WebHttpsRedirect</c>). Cel to pierwszy
    /// adres https:// z faktycznie otwartych adresów serwera; host zostaje taki, jak w żądaniu (żeby certyfikat
    /// zgadzał się z nazwą, którą wpisał użytkownik), zmienia się schemat i port. Bez adresu https przekierowanie
    /// nie działa (panel nie zostaje bez dostępu).
    /// </summary>
    public static class WebHttpsRedirect
    {
        /// <summary>Port https z adresów serwera (<c>*</c>, <c>+</c>, nazwy i IP) albo null, gdy nie ma adresu https.</summary>
        public static int? FindHttpsPort(IEnumerable<string> addresses)
        {
            foreach (string address in addresses ?? Array.Empty<string>())
            {
                if (!address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string rest = address["https://".Length..];
                int slash = rest.IndexOf('/');
                string authority = slash >= 0 ? rest[..slash] : rest;
                int colon = authority.LastIndexOf(':');
                if (colon > authority.LastIndexOf(']') && int.TryParse(authority[(colon + 1)..], out int port) && port is > 0 and <= 65535)
                {
                    return port;
                }

                return 443;
            }

            return null;
        }

        /// <summary>Adres docelowy przekierowania albo null (żądanie już po https, albo nie ma dokąd).</summary>
        public static string BuildTarget(string scheme, HostString host, PathString pathBase, PathString path, QueryString query,
            IEnumerable<string> addresses)
        {
            if (string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase) || !host.HasValue)
            {
                return null;
            }

            int? port = FindHttpsPort(addresses);
            if (port == null)
            {
                return null;
            }

            var target = new HostString(host.Host, port.Value);
            string authority = port == 443 ? host.Host.Contains(':') ? $"[{host.Host.Trim('[', ']')}]" : host.Host : target.ToUriComponent();
            return $"https://{authority}{pathBase}{path}{query}";
        }
    }
}
