using System;
using System.Net;
using System.Net.Sockets;

namespace Huherko.FakeSmtp.Server.Listeners
{
    /// <summary>Adresy i konflikty listenerów (etap 11a, ADR-030).</summary>
    public static class ListenerAddress
    {
        /// <summary>Parsuje adres IP (dopuszcza nawiasy <c>[::1]</c>); bez nazw hostów i bez <c>*</c>.</summary>
        public static bool TryParse(string input, out IPAddress address)
        {
            address = null;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string value = input.Trim();
            if (value.StartsWith('[') && value.EndsWith(']'))
            {
                value = value[1..^1];
            }

            // IPAddress.TryParse przyjmuje też "1" albo "1.2" (zapis skrócony IPv4); wymagamy pełnej postaci.
            if (!IPAddress.TryParse(value, out IPAddress parsed))
            {
                return false;
            }

            if (parsed.AddressFamily == AddressFamily.InterNetwork && value.Split('.').Length != 4)
            {
                return false;
            }

            address = Normalize(parsed);
            return true;
        }

        /// <summary>IPv4 zapisany jako IPv4-mapped IPv6 zamieniany na IPv4.</summary>
        public static IPAddress Normalize(IPAddress address) =>
            address != null && address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        public static bool IsWildcard(IPAddress address) =>
            address != null && (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any));

        public static string FormatEndpoint(IPAddress address, int port)
        {
            if (address == null)
            {
                return port.ToString();
            }

            return address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]:{port}" : $"{address}:{port}";
        }

        /// <summary>
        /// Czy dwa listenery będą walczyć o ten sam port. Zachowawczo: wildcard (<c>0.0.0.0</c>, <c>::</c> w trybie
        /// dual-mode) koliduje z każdym adresem na tym porcie, <c>::1</c> koliduje z loopbackiem IPv4 (biblioteka SMTP
        /// binduje wtedy oba), poza tym konflikt tylko przy tym samym adresie. Port 0 (przydział przez system) nie koliduje.
        /// </summary>
        public static bool Overlaps(IPAddress a, int portA, IPAddress b, int portB)
        {
            if (portA != portB || portA == 0)
            {
                return false;
            }

            a = Normalize(a);
            b = Normalize(b);
            if (a == null || b == null || IsWildcard(a) || IsWildcard(b))
            {
                return true;
            }

            if (SameAddress(a, b))
            {
                return true;
            }

            bool aV6Loopback = a.Equals(IPAddress.IPv6Loopback);
            bool bV6Loopback = b.Equals(IPAddress.IPv6Loopback);
            return (aV6Loopback && IPAddress.IsLoopback(b)) || (bV6Loopback && IPAddress.IsLoopback(a));
        }

        /// <summary>Porównanie bajtów adresu (bez ScopeId).</summary>
        public static bool SameAddress(IPAddress a, IPAddress b) =>
            a.AddressFamily == b.AddressFamily && a.GetAddressBytes().AsSpan().SequenceEqual(b.GetAddressBytes());
    }
}
