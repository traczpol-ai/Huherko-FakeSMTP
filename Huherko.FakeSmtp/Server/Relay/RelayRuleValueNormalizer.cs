using System;
using System.Linq;
using System.Net;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>
    /// Walidacja, normalizacja i dopasowanie wartości warunków reguł relay (ADR-048). Adresy, domeny i IP przechodzą
    /// przez te same funkcje co reguły ACL (<see cref="AccessRuleValueNormalizer"/>, <see cref="AclAddressNormalizer"/>),
    /// więc reguła relay i reguła dostępu z tą samą wartością znaczą to samo. Ponad ACL: wzorzec <c>*.example.com</c>
    /// (poddomeny) dla domen i nazw serwerów oraz adres albo podsieć CIDR w jednym typie warunku IP.
    /// </summary>
    public static class RelayRuleValueNormalizer
    {
        public const string WildcardPrefix = "*.";

        public static bool TryNormalize(RelayRuleConditionType type, string raw, out string normalized, out string error)
        {
            normalized = null;
            error = null;

            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "The condition value cannot be empty.";
                return false;
            }

            string value = raw.Trim();
            switch (type)
            {
                case RelayRuleConditionType.SENDER_EMAIL:
                case RelayRuleConditionType.RECIPIENT_EMAIL:
                    return AccessRuleValueNormalizer.TryNormalize(AccessRuleType.RECIPIENT_EMAIL, value, out normalized, out error);

                case RelayRuleConditionType.SENDER_DOMAIN:
                case RelayRuleConditionType.RECIPIENT_DOMAIN:
                    return TryNormalizeDomainPattern(value.StartsWith('@') ? value.Substring(1) : value,
                        "The value must be a domain (e.g. example.com) or a subdomain pattern (*.example.com).", out normalized, out error);

                case RelayRuleConditionType.SOURCE_HOST:
                case RelayRuleConditionType.RELAY_HOST:
                    return TryNormalizeDomainPattern(value,
                        "The value must be a server name (e.g. mail.example.com) or a pattern (*.example.com).", out normalized, out error);

                case RelayRuleConditionType.SOURCE_IP:
                case RelayRuleConditionType.RELAY_IP:
                {
                    AccessRuleType aclType = value.Contains('/') ? AccessRuleType.SOURCE_IP_SUBNET : AccessRuleType.SOURCE_IP;
                    if (AccessRuleValueNormalizer.TryNormalize(aclType, value, out normalized, out error))
                    {
                        return true;
                    }

                    if (aclType == AccessRuleType.SOURCE_IP)
                    {
                        error = "The value must be an IPv4/IPv6 address (e.g. 192.0.2.10) or a CIDR subnet (e.g. 10.0.0.0/8).";
                    }

                    return false;
                }

                default:
                    error = "Unknown condition type.";
                    return false;
            }
        }

        private static bool TryNormalizeDomainPattern(string value, string message, out string normalized, out string error)
        {
            normalized = null;
            bool wildcard = value.StartsWith(WildcardPrefix, StringComparison.Ordinal);
            string domain = wildcard ? value.Substring(WildcardPrefix.Length) : value;

            if (domain.Contains('*') || domain.StartsWith('[') || domain.Contains(':')
                || !AccessRuleValueNormalizer.TryNormalize(AccessRuleType.SENDER_DOMAIN, domain, out string normalizedDomain, out _)
                || normalizedDomain.StartsWith('.') || normalizedDomain.Contains(".."))
            {
                error = message;
                return false;
            }

            if (IPAddress.TryParse(normalizedDomain, out _))
            {
                error = message + " Use a condition of an IP type for an IP address.";
                return false;
            }

            normalized = wildcard ? WildcardPrefix + normalizedDomain : normalizedDomain;
            error = null;
            return true;
        }

        public const int DefaultTargetPort = 25;

        /// <summary>
        /// Serwer docelowy reguły: adres IPv4/IPv6 (także w nawiasach <c>[...]</c>) albo nazwa DNS. Nazwa jest zapisywana
        /// w ASCII (Punycode), małymi literami, bez kropki końcowej.
        /// </summary>
        public static bool TryNormalizeTargetHost(string raw, out string normalized, out string error)
        {
            normalized = null;
            error = "The target server must be an IP address (e.g. 192.0.2.25) or a DNS name (e.g. smtp.example.com).";
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string value = raw.Trim();
            if (value.StartsWith('[') && value.EndsWith(']'))
            {
                value = value.Substring(1, value.Length - 2);
            }

            if (IPAddress.TryParse(value, out IPAddress ip))
            {
                if (!value.Contains(':') && value.Count(c => c == '.') != 3)
                {
                    return false;
                }

                normalized = AclAddressNormalizer.NormalizeIp(ip);
                error = null;
                return normalized != null;
            }

            string host = value.TrimEnd('.');
            if (host.Length == 0 || host.Length > 253 || host.StartsWith('.') || host.Contains("..")
                || host.Any(c => !(char.IsLetterOrDigit(c) || c == '-' || c == '.')) || host.All(c => char.IsDigit(c) || c == '.'))
            {
                return false;
            }

            try
            {
                string ascii = new System.Globalization.IdnMapping().GetAscii(host).ToLowerInvariant();
                if (ascii.Split('.').Any(label => label.Length == 0 || label.Length > 63 || label.StartsWith('-') || label.EndsWith('-')))
                {
                    return false;
                }

                normalized = ascii;
                error = null;
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>Czy znormalizowana domena (albo nazwa serwera) pasuje do znormalizowanego wzorca.</summary>
        public static bool DomainMatches(string pattern, string domain)
        {
            if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(domain))
            {
                return false;
            }

            if (pattern.StartsWith(WildcardPrefix, StringComparison.Ordinal))
            {
                string suffix = pattern.Substring(1); // ".example.com"
                return domain.Length > suffix.Length && domain.EndsWith(suffix, StringComparison.Ordinal);
            }

            return string.Equals(pattern, domain, StringComparison.Ordinal);
        }

        /// <summary>Czy adres IP (16 bajtów, jak <see cref="AclAddressNormalizer.IpToBytes"/>) pasuje do adresu albo podsieci.</summary>
        public static bool IpMatches(string pattern, byte[] ipBytes)
        {
            if (string.IsNullOrEmpty(pattern) || ipBytes == null)
            {
                return false;
            }

            if (pattern.Contains('/'))
            {
                IpByteRange range = AccessRuleValueNormalizer.ToByteRange(pattern);
                return range != null && Compare(ipBytes, range.Start) >= 0 && Compare(ipBytes, range.End) <= 0;
            }

            byte[] single = AclAddressNormalizer.IpToBytes(AclAddressNormalizer.ParseIp(pattern));
            return single != null && single.SequenceEqual(ipBytes);
        }

        private static int Compare(byte[] a, byte[] b)
        {
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                int c = a[i].CompareTo(b[i]);
                if (c != 0)
                {
                    return c;
                }
            }

            return a.Length.CompareTo(b.Length);
        }
    }
}
