using System;
using System.Globalization;
using System.Net;
using System.Text;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>Znormalizowany adres e-mail: pełny adres i domena (Unicode, małe litery).</summary>
    public sealed record NormalizedAddress(string Address, string Domain);

    /// <summary>
    /// Jedna, wspólna normalizacja adresów, domen i adresów IP dla pól ACL (etap 5a, ADR-021). Te same funkcje
    /// muszą być użyte przy zapisie wartości reguł ACL (etap 5b), inaczej dopasowanie dokładne w SQL nie zadziała.
    /// </summary>
    public static class AclAddressNormalizer
    {
        /// <summary>Górny limit długości wartości (limit linii RFC 5322); dłuższe wartości nie są adresem.</summary>
        public const int MaxLength = 998;

        private static readonly IdnMapping Idn = new IdnMapping { AllowUnassigned = true, UseStd3AsciiRules = false };

        /// <summary>
        /// Normalizuje adres z koperty lub nagłówka: obcina spacje i nawiasy <c>&lt;&gt;</c>, usuwa przestarzałą
        /// trasę źródłową (<c>@a,@b:user@x</c>), dekoduje Punycode w domenie, stosuje NFC i małe litery
        /// (także w części lokalnej, świadomie, bo ACL porównuje adresy bez rozróżniania wielkości liter).
        /// Zwraca <c>null</c> dla pustego adresu (np. nadawca <c>&lt;&gt;</c>) i dla wartości, które nie są adresem.
        /// </summary>
        public static NormalizedAddress Normalize(string raw)
        {
            if (raw == null)
            {
                return null;
            }

            string value = raw.Trim();
            if (value.StartsWith('<') && value.EndsWith('>'))
            {
                value = value.Substring(1, value.Length - 2).Trim();
            }

            if (value.StartsWith('@'))
            {
                int colon = value.IndexOf(':');
                value = colon >= 0 ? value.Substring(colon + 1) : string.Empty;
            }

            if (value.Length == 0 || value.Length > MaxLength)
            {
                return null;
            }

            foreach (char c in value)
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '<' || c == '>' || c == ',')
                {
                    return null;
                }
            }

            int at = value.LastIndexOf('@');
            if (at == 0 || at == value.Length - 1)
            {
                return null;
            }

            if (at < 0)
            {
                // Adres bez domeny (RFC 5321 dopuszcza np. RCPT TO:<postmaster>).
                return new NormalizedAddress(Lower(value), null);
            }

            string domain = NormalizeDomain(value.Substring(at + 1));
            if (domain == null)
            {
                return null;
            }

            string local = Lower(value.Substring(0, at));
            return new NormalizedAddress(local + "@" + domain, domain);
        }

        /// <summary>
        /// Normalizuje domenę: bez kropki końcowej, Punycode zdekodowany do Unicode, NFC, małe litery.
        /// Literały adresowe (<c>[1.2.3.4]</c>) zostają w postaci literału. Zwraca <c>null</c> dla pustej wartości.
        /// </summary>
        public static string NormalizeDomain(string raw)
        {
            if (raw == null)
            {
                return null;
            }

            string domain = raw.Trim().TrimEnd('.');
            if (domain.Length == 0)
            {
                return null;
            }

            if (domain.StartsWith('['))
            {
                return Lower(domain);
            }

            try
            {
                domain = Idn.GetUnicode(domain);
            }
            catch (ArgumentException)
            {
                // Niepoprawny Punycode albo etykieta: zostawiamy wartość, tylko normalizujemy wielkość liter.
            }

            return Lower(domain);
        }

        /// <summary>Postać tekstowa adresu IP: IPv4-mapped IPv6 zamienione na IPv4, bez identyfikatora strefy.</summary>
        public static string NormalizeIp(IPAddress address)
        {
            IPAddress canonical = Canonicalize(address);
            return canonical?.ToString();
        }

        /// <summary>Adres IP jako 16 bajtów (IPv4 jako <c>::ffff:a.b.c.d</c>), porównywalny leksykograficznie w SQLite.</summary>
        public static byte[] IpToBytes(IPAddress address)
        {
            IPAddress canonical = Canonicalize(address);
            if (canonical == null)
            {
                return null;
            }

            return canonical.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                ? canonical.MapToIPv6().GetAddressBytes()
                : canonical.GetAddressBytes();
        }

        /// <summary>Parsuje tekst adresu IP zapisany przez upstream w <c>Session.ClientAddress</c>.</summary>
        public static IPAddress ParseIp(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            return IPAddress.TryParse(value.Trim(), out IPAddress parsed) ? Canonicalize(parsed) : null;
        }

        private static IPAddress Canonicalize(IPAddress address)
        {
            if (address == null)
            {
                return null;
            }

            if (address.IsIPv4MappedToIPv6)
            {
                return address.MapToIPv4();
            }

            if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0)
            {
                return new IPAddress(address.GetAddressBytes());
            }

            return address;
        }

        private static string Lower(string value) => value.Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }
}
