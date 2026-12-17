using System;
using Microsoft.AspNetCore.Http;

namespace Huherko.FakeSmtp.Hubs
{
    /// <summary>
    /// R5-002: WebSocket nie podlega CORS, a ADR-083 (Sec-Fetch-Site) obejmowało tylko <c>/api</c>. Strona z innego pochodzenia tej samej
    /// witryny (inny port albo subdomena tego samego hosta; SameSite=Strict ich nie odróżnia) mogła otworzyć <c>/hubs/notifications</c>
    /// z cookie ofiary i czytać zdarzenia na żywo (nazwy mailboxów, a dla administratora log serwera i sesje SMTP).
    /// Przeglądarka zawsze wysyła <c>Sec-Fetch-Site</c> i <c>Origin</c> przy takim żądaniu i skrypt nie może ich zmienić, więc hub przyjmuje
    /// wyłącznie żądania z tego samego pochodzenia (albo bez obu nagłówków: klienty spoza przeglądarki, np. z tokenem API).
    /// </summary>
    public static class HubOriginPolicy
    {
        public const string HubPathPrefix = "/hubs";

        public static bool AppliesTo(HttpRequest request) =>
            request.Path.StartsWithSegments(HubPathPrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>Czy żądanie do huba pochodzi z tego samego pochodzenia (albo nie z przeglądarki).</summary>
        public static bool IsAllowed(HttpRequest request)
        {
            string site = request.Headers["Sec-Fetch-Site"].ToString();
            if (!string.IsNullOrEmpty(site))
            {
                return string.Equals(site, "same-origin", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(site, "none", StringComparison.OrdinalIgnoreCase);
            }

            // Starsza przeglądarka bez Sec-Fetch-Site: Origin musi wskazywać ten sam host i port co żądanie.
            string origin = request.Headers.Origin.ToString();
            if (string.IsNullOrEmpty(origin))
            {
                return true;
            }

            if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri uri))
            {
                return false;
            }

            HostString host = request.Host;
            int defaultPort = string.Equals(request.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 : 80;
            int requestPort = host.Port ?? defaultPort;
            return string.Equals(uri.Host, host.Host, StringComparison.OrdinalIgnoreCase) && uri.Port == requestPort;
        }
    }
}
