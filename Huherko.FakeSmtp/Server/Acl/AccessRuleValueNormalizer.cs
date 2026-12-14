using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>Zakres adresów IP jako 16-bajtowe granice (IPv4 jako IPv4-mapped), zgodne z <c>Message.ClientAddressBytes</c>.</summary>
    public sealed record IpByteRange(byte[] Start, byte[] End);

    /// <summary>Listener SMTP z reguły <see cref="AccessRuleType.SMTP_LISTENER"/>; <see cref="Address"/> = <c>null</c> oznacza dowolny adres.</summary>
    public sealed record SmtpListenerValue(string Address, int Port);

    /// <summary>
    /// Walidacja i normalizacja wartości reguł ACL (etap 5c, ADR-022). Adresy, domeny i IP przechodzą przez
    /// <see cref="AclAddressNormalizer"/>, tak samo jak pola wiadomości przy odbiorze (ADR-021), więc dopasowanie
    /// dokładne w SQL porównuje wartości w tej samej postaci. Wartość niepoprawna jest odrzucana z komunikatem.
    /// </summary>
    public static class AccessRuleValueNormalizer
    {
        public static bool TryNormalize(AccessRuleType type, string raw, out string normalized, out string error)
        {
            normalized = null;
            error = null;

            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "The rule value cannot be empty.";
                return false;
            }

            string value = raw.Trim();
            if (AclObjects.IsReference(value))
            {
                // ADR-055: odwołanie do grupy obiektów ($nazwa); istnienie i rodzaj grupy sprawdza serwis zapisu.
                if (AclObjects.KindFor(type) == null)
                {
                    error = "Object groups cannot be used with this rule type.";
                    return false;
                }

                if (!AclObjects.TryParseReference(value, out string groupName))
                {
                    error = "The object group reference must be $ followed by the group name (1 to 100 characters).";
                    return false;
                }

                normalized = AclObjects.ReferencePrefix + groupName;
                return true;
            }

            switch (type)
            {
                case AccessRuleType.RECIPIENT_EMAIL:
                case AccessRuleType.ENVELOPE_SENDER:
                case AccessRuleType.HEADER_FROM:
                {
                    NormalizedAddress address = AclAddressNormalizer.Normalize(value);
                    if (address == null || address.Domain == null)
                    {
                        error = "The value must be a single email address with a domain.";
                        return false;
                    }

                    normalized = address.Address;
                    return true;
                }

                case AccessRuleType.SENDER_DOMAIN:
                {
                    string domain = value.StartsWith('@') ? value.Substring(1) : value;
                    if (domain.Length == 0 || domain.Length > 255 || domain.Contains('@') || HasInvalidChars(domain))
                    {
                        error = "The value must be a domain name (e.g. example.com).";
                        return false;
                    }

                    normalized = AclAddressNormalizer.NormalizeDomain(domain);
                    if (normalized == null)
                    {
                        error = "The value must be a domain name (e.g. example.com).";
                        return false;
                    }

                    return true;
                }

                case AccessRuleType.SOURCE_IP:
                {
                    IPAddress ip = value.Contains('/') ? null : AclAddressNormalizer.ParseIp(value);
                    if (ip == null)
                    {
                        error = "The value must be an IPv4 or IPv6 address (for a range use type SOURCE_IP_SUBNET).";
                        return false;
                    }

                    normalized = AclAddressNormalizer.NormalizeIp(ip);
                    return true;
                }

                case AccessRuleType.SOURCE_IP_SUBNET:
                    return TryNormalizeSubnet(value, out normalized, out error);

                case AccessRuleType.SMTP_LISTENER:
                {
                    if (!TryParseListener(value, out SmtpListenerValue listener))
                    {
                        error = "The value must be a port (e.g. 2525) or address:port (e.g. 10.0.0.5:2525, [::1]:2525).";
                        return false;
                    }

                    normalized = FormatListener(listener);
                    return true;
                }

                default:
                    error = "Unknown rule type.";
                    return false;
            }
        }

        /// <summary>Jak <see cref="TryNormalize"/>, ale zwraca <c>null</c> zamiast błędu.</summary>
        public static string NormalizeOrNull(AccessRuleType type, string raw) =>
            TryNormalize(type, raw, out string normalized, out _) ? normalized : null;

        /// <summary>
        /// Podsieć CIDR w postaci kanonicznej <c>adres-sieci/prefiks</c>. Adres z ustawionymi bitami hosta jest
        /// odrzucany (np. <c>10.0.0.5/8</c>), bo zwykle oznacza pomyłkę; komunikat podaje poprawną postać.
        /// </summary>
        private static bool TryNormalizeSubnet(string value, out string normalized, out string error)
        {
            normalized = null;
            error = "The value must be a CIDR subnet (e.g. 10.0.0.0/8 or 2001:db8::/32).";

            int slash = value.IndexOf('/');
            if (slash <= 0 || slash != value.LastIndexOf('/'))
            {
                return false;
            }

            IPAddress ip = AclAddressNormalizer.ParseIp(value.Substring(0, slash));
            string prefixText = value.Substring(slash + 1);
            if (ip == null || prefixText.Length == 0 || prefixText.Length > 3 ||
                !int.TryParse(prefixText, NumberStyles.None, CultureInfo.InvariantCulture, out int prefix))
            {
                return false;
            }

            int maxPrefix = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            if (prefix > maxPrefix)
            {
                return false;
            }

            byte[] bytes = ip.GetAddressBytes();
            byte[] network = Mask(bytes, prefix, setHostBits: false);
            var networkIp = new IPAddress(network);
            if (!network.AsSpan().SequenceEqual(bytes))
            {
                error = $"The address has host bits set; the subnet is {networkIp}/{prefix}.";
                return false;
            }

            normalized = $"{AclAddressNormalizer.NormalizeIp(networkIp)}/{prefix}";
            error = null;
            return true;
        }

        /// <summary>Granice zakresu znormalizowanej podsieci w przestrzeni 16 bajtów <c>ClientAddressBytes</c>.</summary>
        public static IpByteRange ToByteRange(string normalizedSubnet)
        {
            if (!TryNormalizeSubnet(normalizedSubnet ?? string.Empty, out string canonical, out _))
            {
                return null;
            }

            int slash = canonical.IndexOf('/');
            IPAddress ip = IPAddress.Parse(canonical.Substring(0, slash));
            int prefix = int.Parse(canonical.Substring(slash + 1), CultureInfo.InvariantCulture);
            byte[] bytes = ip.GetAddressBytes();

            var start = new IPAddress(Mask(bytes, prefix, setHostBits: false));
            var end = new IPAddress(Mask(bytes, prefix, setHostBits: true));
            return new IpByteRange(AclAddressNormalizer.IpToBytes(start), AclAddressNormalizer.IpToBytes(end));
        }

        public static bool TryParseListener(string value, out SmtpListenerValue listener)
        {
            listener = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            value = value.Trim();
            string addressText = null;
            string portText = value;

            if (value.StartsWith('['))
            {
                int close = value.IndexOf("]:", StringComparison.Ordinal);
                if (close < 0)
                {
                    return false;
                }

                addressText = value.Substring(1, close - 1);
                portText = value.Substring(close + 2);
            }
            else if (value.Contains(':'))
            {
                int colon = value.LastIndexOf(':');
                addressText = value.Substring(0, colon);
                if (addressText.Contains(':'))
                {
                    // IPv6 bez nawiasów jest niejednoznaczny z portem.
                    return false;
                }

                portText = value.Substring(colon + 1);
            }

            if (portText.Length == 0 || portText.Length > 5 ||
                !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port < 1 || port > 65535)
            {
                return false;
            }

            string address = null;
            if (addressText != null)
            {
                IPAddress ip = AclAddressNormalizer.ParseIp(addressText);
                if (ip == null)
                {
                    return false;
                }

                address = AclAddressNormalizer.NormalizeIp(ip);
            }

            listener = new SmtpListenerValue(address, port);
            return true;
        }

        private static string FormatListener(SmtpListenerValue listener)
        {
            string port = listener.Port.ToString(CultureInfo.InvariantCulture);
            if (listener.Address == null)
            {
                return port;
            }

            return listener.Address.Contains(':') ? $"[{listener.Address}]:{port}" : $"{listener.Address}:{port}";
        }

        private static byte[] Mask(byte[] bytes, int prefix, bool setHostBits)
        {
            var result = (byte[])bytes.Clone();
            for (int i = 0; i < result.Length; i++)
            {
                int bitsInByte = Math.Clamp(prefix - (i * 8), 0, 8);
                byte networkMask = (byte)(0xFF << (8 - bitsInByte));
                result[i] = setHostBits
                    ? (byte)(result[i] | ~networkMask)
                    : (byte)(result[i] & networkMask);
            }

            return result;
        }

        private static bool HasInvalidChars(string value)
        {
            foreach (char c in value)
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '<' || c == '>' || c == ',' || c == '/' || c == ':')
                {
                    return true;
                }
            }

            return false;
        }
    }
}
