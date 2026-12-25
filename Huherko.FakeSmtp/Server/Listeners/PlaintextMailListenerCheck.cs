using System;
using System.Net;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Listeners
{
    /// <summary>
    /// O5 (ADR-041): czy listener IMAP/POP3 przyjmuje hasła bez TLS z sieci. Hasła kont z bazy (te same co do panelu)
    /// idą wtedy otwartym tekstem. Listener tylko na loopback nie jest zgłaszany (ruch nie opuszcza komputera).
    /// </summary>
    public static class PlaintextMailListenerCheck
    {
        /// <summary>
        /// <c>true</c>, gdy listener IMAP/POP3 słucha poza loopback i dopuszcza logowanie bez szyfrowania: tryb TLS
        /// <c>None</c>, albo <c>StartTls</c> bez wymogu szyfrowania (<c>ImapSecureConnectionRequired</c>/<c>Pop3SecureConnectionRequired</c>,
        /// ustawienie obowiązuje listenery domyślne i dodatkowe).
        /// </summary>
        public static bool AcceptsPlaintextPasswordsFromNetwork(string protocol, string bindAddress, string tlsMode,
            ServerOptions options)
        {
            bool mail = string.Equals(protocol, "IMAP", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(protocol, "POP3", StringComparison.OrdinalIgnoreCase);
            if (!mail || IsLoopback(bindAddress))
            {
                return false;
            }

            if (string.IsNullOrEmpty(tlsMode) || string.Equals(tlsMode, nameof(TlsMode.None), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.Equals(tlsMode, nameof(TlsMode.StartTls), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // R5-006: STARTTLS bez wymogu szyfrowania nadal przyjmuje hasło w jawnym tekście przed STARTTLS (IMAP tak samo jak POP3).
            return string.Equals(protocol, "POP3", StringComparison.OrdinalIgnoreCase)
                ? options?.Pop3SecureConnectionRequired != true
                : options?.ImapSecureConnectionRequired != true;
        }

        /// <summary>Wariant dla uruchamianego listenera (log startu serwera IMAP/POP3).</summary>
        public static bool AcceptsPlaintextPasswordsFromNetwork(ListenerSpec spec, ServerOptions options) =>
            spec != null
            && AcceptsPlaintextPasswordsFromNetwork(spec.Protocol.ToString(), (spec.BindAddress ?? spec.EffectiveAddress)?.ToString(),
                spec.TlsMode.ToString(), options);

        /// <summary>Komunikat ostrzeżenia dla listenera.</summary>
        public static string Warning(ListenerSpec spec) =>
            Warning(spec.Protocol.ToString(), spec.Name, (spec.BindAddress ?? spec.EffectiveAddress)?.ToString(), spec.Port);

        /// <summary>Komunikat ostrzeżenia (diagnostyka i log startu), bez danych wrażliwych.</summary>
        public static string Warning(string protocol, string name, string bindAddress, int port) =>
            $"{protocol} listener {name} ({bindAddress}:{port}) accepts passwords without TLS from the network. "
            + "Set its TLS mode to STARTTLS or Implicit TLS and turn on Require Secure Connection, or bind it to 127.0.0.1.";

        public static bool IsLoopback(string bindAddress)
        {
            if (string.IsNullOrWhiteSpace(bindAddress))
            {
                return false;
            }

            string value = bindAddress.Trim().Trim('[', ']');
            if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IPAddress.TryParse(value, out IPAddress address) && IPAddress.IsLoopback(address);
        }
    }
}
