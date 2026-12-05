using System;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Dodatkowy listener zapisany w bazie (etap 11a, ADR-010, ADR-030). Listener domyślny każdego protokołu nie ma
    /// wiersza: wynika z <c>ServerOptions</c> (port, adres, TLS), więc CLI, zmienne środowiskowe i ustawienia działają
    /// jak w upstream. Tu są wyłącznie listenery dodane przez administratora.
    /// </summary>
    public class Listener
    {
        public Guid Id { get; set; }

        /// <summary>Nazwa unikalna bez rozróżniania wielkości liter (także względem listenerów domyślnych).</summary>
        public string Name { get; set; }

        /// <summary><c>SMTP</c>, <c>IMAP</c> albo <c>POP3</c> (<see cref="Server.Listeners.ListenerProtocol"/>).</summary>
        public string Protocol { get; set; }

        /// <summary>Adres IP w postaci kanonicznej (<c>IPAddress.ToString()</c>): wildcard, loopback albo adres lokalny.</summary>
        public string BindAddress { get; set; }

        public int Port { get; set; }

        public bool Enabled { get; set; } = true;

        public Server.TlsMode TlsMode { get; set; } = Server.TlsMode.None;

        /// <summary>Rośnie przy każdej zmianie; API przyjmuje <c>expectedVersion</c> i zwraca 409 przy cudzej zmianie.</summary>
        public int Version { get; set; } = 1;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
