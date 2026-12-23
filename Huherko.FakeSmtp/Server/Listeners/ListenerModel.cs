using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace Huherko.FakeSmtp.Server.Listeners
{
    /// <summary>Protokół listenera (etap 11, ADR-010, ADR-030).</summary>
    public enum ListenerProtocol
    {
        SMTP,
        IMAP,
        POP3,
    }

    /// <summary>Stan listenera w działającym procesie (nie jest zapisywany w bazie).</summary>
    public enum ListenerRunState
    {
        /// <summary>Nie uruchamiany (serwer protokołu zatrzymany albo jeszcze nie wystartował).</summary>
        Stopped,
        Running,
        /// <summary>Wyłączony przez administratora (<c>Enabled = false</c>).</summary>
        Disabled,
        /// <summary>Próba startu się nie powiodła; <see cref="ListenerState.LastError"/> mówi dlaczego.</summary>
        Failed,
    }

    /// <summary>
    /// Wszystko, czego host protokołu potrzebuje do uruchomienia jednej instancji serwera. Dla listenera domyślnego
    /// <see cref="BindAddress"/> jest <c>null</c>: host liczy adres jak upstream (<c>BindAddress</c>,
    /// <c>AllowRemoteConnections</c>, <c>DisableIPv6</c>), a <see cref="EffectiveAddress"/> służy tylko do wykrywania
    /// konfliktów i wyświetlania.
    /// </summary>
    public sealed record ListenerSpec
    {
        public Guid Id { get; init; }

        public string Name { get; init; }

        public ListenerProtocol Protocol { get; init; }

        /// <summary><c>null</c> = zachowanie upstream (tylko listener domyślny).</summary>
        public IPAddress BindAddress { get; init; }

        public IPAddress EffectiveAddress { get; init; }

        /// <summary>0 = port przydzielony przez system (tylko listener domyślny, jak upstream <c>--smtpport=0</c>).</summary>
        public int Port { get; init; }

        public TlsMode TlsMode { get; init; }

        public bool Enabled { get; init; } = true;

        /// <summary>Listener domyślny wynika z <c>ServerOptions</c> i nie ma wiersza w bazie.</summary>
        public bool IsDefault { get; init; }

        public int Version { get; init; }

        /// <summary>Czy zmiana z <paramref name="other"/> na ten spec wymaga ponownego bindowania (adres, port, TLS, protokół).</summary>
        public bool RequiresRestartFrom(ListenerSpec other) =>
            other == null
            || other.Protocol != Protocol
            || other.Port != Port
            || other.TlsMode != TlsMode
            || !Equals(other.BindAddress, BindAddress);

        public string EndpointText => ListenerAddress.FormatEndpoint(EffectiveAddress ?? BindAddress, Port);
    }

    /// <summary>Uruchomiona instancja serwera dla jednego listenera.</summary>
    public interface IRunningListener
    {
        bool IsRunning { get; }

        IPEndPoint[] Endpoints { get; }

        void Stop();
    }

    /// <summary>
    /// Serwer protokołu, który umie uruchomić instancję dla <see cref="ListenerSpec"/> (etap 11a: SMTP w
    /// <see cref="FakeSmtpServer"/>; IMAP i POP3 w etapie 11b).
    /// </summary>
    public interface IListenerHost
    {
        ListenerProtocol Protocol { get; }

        /// <summary>Listener domyślny z bieżących <c>ServerOptions</c>; <c>null</c>, gdy protokół jest wyłączony (np. <c>ImapPort</c> = null).</summary>
        ListenerSpec GetDefaultSpec();

        /// <summary>Binduje i uruchamia instancję. Wyjątek (np. port zajęty) = nic nie zostało uruchomione.</summary>
        IRunningListener Start(ListenerSpec spec);
    }

    /// <summary>Listener as the API shows it: configuration and state in the process.</summary>
    public sealed class ListenerState
    {
        public Guid Id { get; init; }
        public string Name { get; init; }
        public string Protocol { get; init; }
        public string BindAddress { get; init; }
        public int Port { get; init; }
        public string TlsMode { get; init; }
        public bool Enabled { get; init; }
        public bool IsDefault { get; init; }
        /// <summary>The default listener is changed in Settings (ServerOptions), not with the listener API.</summary>
        public bool ManagedBySettings { get; init; }
        public int Version { get; init; }
        public string Status { get; init; }
        public string LastError { get; init; }
        public DateTime? StatusChangedAt { get; init; }
        public string[] ListeningEndpoints { get; init; } = Array.Empty<string>();
    }

    /// <summary>Body of POST, PUT and validate.</summary>
    public sealed class ListenerInput
    {
        public string Name { get; set; }
        public string Protocol { get; set; }
        public string BindAddress { get; set; }
        public int? Port { get; set; }
        public bool? Enabled { get; set; }
        public string TlsMode { get; set; }
        /// <summary>Version from reading (PUT/DELETE); different from the current one = 409.</summary>
        public int? ExpectedVersion { get; set; }
    }

    public enum ListenerOperationError
    {
        None,
        NotFound,
        Validation,
        VersionConflict,
        /// <summary>Walidacja przeszła, ale bind/start się nie udał; poprzedni stan przywrócony.</summary>
        StartFailed,
        /// <summary>Zapis w bazie się nie udał; stan w procesie przywrócony.</summary>
        PersistFailed,
        /// <summary>Listener domyślny zmienia się w Settings.</summary>
        ManagedBySettings,
    }

    public sealed class ListenerOperationResult
    {
        public ListenerOperationError Error { get; init; }
        public bool Succeeded => Error == ListenerOperationError.None;
        public IDictionary<string, string[]> ValidationErrors { get; init; } = new Dictionary<string, string[]>();
        public string Message { get; init; }
        public ListenerState Listener { get; init; }
        /// <summary>Czy po nieudanej zmianie udało się przywrócić poprzednią instancję (rollback).</summary>
        public bool? RolledBack { get; init; }

        public static ListenerOperationResult Ok(ListenerState state) => new() { Listener = state };

        public static ListenerOperationResult Fail(ListenerOperationError error, string message, ListenerState state = null, bool? rolledBack = null) =>
            new() { Error = error, Message = message, Listener = state, RolledBack = rolledBack };

        public static ListenerOperationResult Invalid(IDictionary<string, string[]> errors) =>
            new() { Error = ListenerOperationError.Validation, ValidationErrors = errors, Message = "Listener validation failed." };
    }
}
