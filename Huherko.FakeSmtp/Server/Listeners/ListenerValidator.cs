using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Listeners
{
    /// <summary>
    /// Walidacja listenera przed jakąkolwiek zmianą (etap 11a, GAP wym. 33, ADR-030): nazwa, protokół, port 1–65535,
    /// adres IP lokalny albo wildcard, IPv6 tylko gdy dostępne i niewyłączone, konflikty z innymi listenerami
    /// (włącznie z domyślnymi SMTP/IMAP/POP3 z ustawień). Próbny <c>bind()</c> robi <see cref="ListenerManager"/>,
    /// bo zależy od tego, które gniazda trzyma sam proces.
    /// </summary>
    public sealed class ListenerValidator
    {
        /// <summary>Protokoły z dynamicznymi listenerami (SMTP od 11a, IMAP i POP3 od 11b).</summary>
        public static readonly IReadOnlyCollection<ListenerProtocol> SupportedProtocols = new[] { ListenerProtocol.SMTP, ListenerProtocol.IMAP, ListenerProtocol.POP3 };

        private readonly ILocalAddressProvider addresses;

        public ListenerValidator(ILocalAddressProvider addresses)
        {
            this.addresses = addresses;
        }

        /// <param name="input">Dane z API.</param>
        /// <param name="id">Id listenera (nowy albo edytowany).</param>
        /// <param name="others">Pozostałe listenery: domyślne i z bazy, bez edytowanego.</param>
        /// <param name="serverOptions">Bieżące ustawienia serwera (np. DisableIPv6 przy sprawdzaniu adresu).</param>
        /// <param name="version">Wersja rekordu listenera (optymistyczna współbieżność).</param>
        public (IDictionary<string, string[]> Errors, ListenerSpec Spec) Validate(ListenerInput input, Guid id, IEnumerable<ListenerSpec> others,
            ServerOptions serverOptions, int version)
        {
            var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            void Add(string field, string message)
            {
                if (!errors.TryGetValue(field, out var list))
                {
                    errors[field] = list = new List<string>();
                }

                list.Add(message);
            }

            input ??= new ListenerInput();
            var otherList = (others ?? Enumerable.Empty<ListenerSpec>()).Where(o => o.Id != id).ToList();

            string name = input.Name?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                Add("name", "Name is required.");
            }
            else if (name.Length > ListenerModelConfiguration.NameMaxLength)
            {
                Add("name", $"Name must be at most {ListenerModelConfiguration.NameMaxLength} characters.");
            }
            else if (name.Any(char.IsControl))
            {
                Add("name", "Name must not contain control characters.");
            }
            else if (otherList.Any(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase))
                     || DefaultNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
            {
                Add("name", $"A listener named '{name}' already exists.");
            }

            ListenerProtocol protocol = ListenerProtocol.SMTP;
            if (string.IsNullOrWhiteSpace(input.Protocol))
            {
                Add("protocol", "Protocol is required (SMTP, IMAP or POP3).");
            }
            else if (!Enum.TryParse(input.Protocol.Trim(), true, out protocol) || !Enum.IsDefined(protocol) || int.TryParse(input.Protocol, out _))
            {
                Add("protocol", "Protocol must be SMTP, IMAP or POP3.");
            }
            else if (!SupportedProtocols.Contains(protocol))
            {
                Add("protocol", $"Additional {protocol} listeners are not supported yet; change the {protocol} port in Settings.");
            }

            int port = input.Port ?? 0;
            if (input.Port == null)
            {
                Add("port", "Port is required.");
            }
            else if (port < 1 || port > 65535)
            {
                Add("port", "Port must be between 1 and 65535.");
            }

            TlsMode tlsMode = TlsMode.None;
            if (string.IsNullOrWhiteSpace(input.TlsMode))
            {
                // ADR-099: passwords go over IMAP and POP3, so they are encrypted unless the administrator asks for None.
                tlsMode = protocol is ListenerProtocol.IMAP or ListenerProtocol.POP3 ? TlsMode.StartTls : TlsMode.None;
            }
            else if (!Enum.TryParse(input.TlsMode.Trim(), true, out tlsMode) || !Enum.IsDefined(tlsMode) || int.TryParse(input.TlsMode, out _))
            {
                Add("tlsMode", "TLS mode must be None, StartTls or ImplicitTls.");
            }

            IPAddress address = null;
            if (string.IsNullOrWhiteSpace(input.BindAddress))
            {
                Add("bindAddress", "Bind address is required (an IP address of this machine, 127.0.0.1, ::1, 0.0.0.0 or ::).");
            }
            else if (!ListenerAddress.TryParse(input.BindAddress, out address))
            {
                Add("bindAddress", "Bind address must be an IP address (host names are not allowed).");
            }
            else
            {
                string addressError = CheckAddress(address, serverOptions);
                if (addressError != null)
                {
                    Add("bindAddress", addressError);
                    address = null;
                }
            }

            bool enabled = input.Enabled ?? true;
            if (enabled && address != null && port is >= 1 and <= 65535)
            {
                foreach (var other in otherList.Where(o => o.Enabled))
                {
                    if (ListenerAddress.Overlaps(address, port, other.EffectiveAddress ?? other.BindAddress, other.Port))
                    {
                        Add("port", $"Conflicts with listener '{other.Name}' ({other.Protocol} on {other.EndpointText}).");
                    }
                }
            }

            if (errors.Count > 0)
            {
                return (errors.ToDictionary(e => e.Key, e => e.Value.ToArray()), null);
            }

            return (new Dictionary<string, string[]>(), new ListenerSpec
            {
                Id = id,
                Name = name,
                Protocol = protocol,
                BindAddress = address,
                EffectiveAddress = address,
                Port = port,
                TlsMode = tlsMode,
                Enabled = enabled,
                Version = version,
            });
        }

        private static readonly string[] DefaultNames = { DefaultListeners.SmtpName, DefaultListeners.ImapName, DefaultListeners.Pop3Name };

        /// <summary><c>null</c> = adres dozwolony.</summary>
        public string CheckAddress(IPAddress address, ServerOptions serverOptions)
        {
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (serverOptions?.DisableIPv6 == true)
                {
                    return "IPv6 is disabled in Settings (DisableIPv6); use an IPv4 address.";
                }

                if (!addresses.IsIPv6Available())
                {
                    return "IPv6 is not available on this system; use an IPv4 address.";
                }
            }

            if (ListenerAddress.IsWildcard(address) || IPAddress.IsLoopback(address))
            {
                return null;
            }

            if (address.AddressFamily != AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return "Only IPv4 and IPv6 addresses are supported.";
            }

            bool isLocal = addresses.GetLocalAddresses().Any(a => ListenerAddress.SameAddress(a, address));
            return isLocal
                ? null
                : $"{address} is not assigned to any network interface of this machine. Use a local address, 127.0.0.1, ::1, 0.0.0.0 (all IPv4) or :: (all).";
        }
    }
}
