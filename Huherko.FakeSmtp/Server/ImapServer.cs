using LumiSoft.Net;
using LumiSoft.Net.IMAP.Server;
using LumiSoft.Net.MIME;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.DbModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using System.Net.NetworkInformation;
using Serilog;
using Microsoft.Extensions.Hosting;
using System.Threading;
using Microsoft.AspNetCore.Http;
using Org.BouncyCastle.Utilities.Net;
using Huherko.FakeSmtp.Server.Settings;
using DeepEqual.Syntax;
using MailKit.Net.Imap;
using Huherko.FakeSmtp.Server.Listeners;

namespace Huherko.FakeSmtp.Server
{
    public partial class ImapServer : IHostedService, IListenerHost
    {
        public ImapServer(IOptionsMonitor<ServerOptions> serverOptions, ScriptingHost scriptingHost, IServiceScopeFactory serviceScopeFactory,
            ListenerManager listenerManager = null)
        {
            this.serverOptions = serverOptions;
            this.serviceScopeFactory = serviceScopeFactory;
            this.scriptingHost = scriptingHost;

            // Etap 11b (ADR-031): listener domyślny (ImapPort) i dodatkowe z bazy prowadzi ListenerManager.
            var localAddresses = new LocalAddressProvider();
            this.listeners = listenerManager ?? new ListenerManager(new EfListenerStore(serviceScopeFactory), serverOptions,
                new ListenerValidator(localAddresses), localAddresses);
            this.listeners.RegisterHost(this);

            IDisposable eventHandler = null;
            var obs = Observable.FromEvent<ServerOptions>(e => eventHandler = serverOptions.OnChange(e), e => eventHandler.Dispose());
            obs.Throttle(TimeSpan.FromMilliseconds(100)).Subscribe(OnServerOptionsChanged);

        }

        private void OnServerOptionsChanged(ServerOptions serverOptions)
        {
            if (serverOptions.WithoutFileLog().IsDeepEqual(this.lastStartOptions?.WithoutFileLog()))
            {
                return;
            }

            if (IsRunning)
            {
                Stop();

                TryStart();
            }
        }

        public bool IsRunning => listeners.IsAnyRunning(ListenerProtocol.IMAP);

        /// <summary>Punkty nasłuchu wszystkich instancji IMAP (domyślna pierwsza).</summary>
        public IPEndPoint[] ListeningEndpoints => listeners.GetEndpoints(ListenerProtocol.IMAP);

        public void TryStart()
        {
            this.lastStartOptions = serverOptions.CurrentValue with { };

            if (!serverOptions.CurrentValue.ImapPort.HasValue)
            {
                log.Information("IMAP server disabled - no port configured");
            }

            // Listener domyślny + włączone listenery z bazy; błąd jednego nie blokuje pozostałych (stan Failed).
            listeners.StartProtocol(ListenerProtocol.IMAP);
        }

        // ---------------------------------------------------------------- IListenerHost (etap 11b, ADR-031)

        ListenerProtocol IListenerHost.Protocol => ListenerProtocol.IMAP;

        ListenerSpec IListenerHost.GetDefaultSpec() => DefaultListeners.Imap(serverOptions.CurrentValue);

        IRunningListener IListenerHost.Start(ListenerSpec spec)
        {
            ServerOptions options = serverOptions.CurrentValue;
            List<IPBindInfo> bindings = spec.BindAddress == null ? CreateDefaultBindings(options, spec) : CreateBindings(options, spec);

            var imapServer = new IMAP_Server()
            {
                Bindings = bindings.ToArray(),
                GreetingText = "Huherko FakeSMTP",
                // Security audit 2026-12 (SA-004): same cap as SMTP (0 = unlimited). The library answers "* NO ... too many connections".
                MaxConnections = Math.Max(0, options.MaxConnections),
            };
            imapServer.SessionCreated += (o, ea) => new SessionHandler(ea.Session, scriptingHost, serverOptions, this.serviceScopeFactory, imapServer);

            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            int started = 0;
            imapServer.Error += (s, ea) => errors.Enqueue(ea.Exception);
            imapServer.Started += (s, ea) => Interlocked.Increment(ref started);

            imapServer.Start();

            // LumiSoft binduje w tle i zgłasza Started albo Error osobno dla każdego bindingu.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (Volatile.Read(ref started) + errors.Count < bindings.Count && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(20);
            }

            var points = SafeListeningEndpoints(imapServer);
            if (points.Length == 0)
            {
                try
                {
                    imapServer.Stop();
                }
                catch
                {
                }

                Exception error = errors.TryPeek(out var first) ? first : new TimeoutException("IMAP server did not start within 30 seconds.");
                if (spec.IsDefault)
                {
                    log.Error(error, "IMAP server failed to start. Port: {port}, BindAddress: {bindAddress}, ExceptionType: {exceptionType}",
                        spec.Port, options.BindAddress ?? "Any", error.GetType().Name);
                }

                throw error;
            }

            foreach (var e in errors)
            {
                // Np. :: (dual-mode) już trzyma port, więc zapasowe 0.0.0.0 się nie binduje - jak w upstream.
                log.Debug(e, "IMAP binding error ignored because another binding of the same listener is active");
            }

            if (spec.IsDefault)
            {
                foreach (var ep in points)
                {
                    log.Information("IMAP Server is listening on port {port} ({address})", ep.Port, ep.Address);
                }
            }

            if (Listeners.PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork(spec, options))
            {
                // O5 (ADR-041): hasła kont otwartym tekstem w sieci.
                log.Warning("{warning}", Listeners.PlaintextMailListenerCheck.Warning(spec));
            }

            return new RunningImapListener(imapServer);
        }

        private List<IPBindInfo> CreateBindings(ServerOptions options, ListenerSpec spec)
        {
            if (spec.TlsMode == TlsMode.None)
            {
                return new List<IPBindInfo> { new IPBindInfo(options.HostName, BindInfoProtocol.TCP, spec.BindAddress, spec.Port) };
            }

            // Etap 11b: IMAP z TLS na dodatkowym listenerze (LumiSoft: SSL = od razu TLS, TLS = STARTTLS), certyfikat z ustawień.
            var cert = CertificateHelper.GetTlsCertificate(options with { TlsMode = spec.TlsMode }, log);
            var sslMode = spec.TlsMode == TlsMode.ImplicitTls ? SslMode.SSL : SslMode.TLS;
            return new List<IPBindInfo> { new IPBindInfo(options.HostName, BindInfoProtocol.TCP, spec.BindAddress, spec.Port, sslMode, cert) };
        }

        /// <summary>Bindingi listenera domyślnego dokładnie jak w upstream (BindAddress, AllowRemoteConnections, IPv6).</summary>
        private List<IPBindInfo> CreateDefaultBindings(ServerOptions options, ListenerSpec spec)
        {
            int port = spec.Port;
            // Listener domyślny ma własny tryb TLS (ImapTlsMode): LumiSoft SSL = od razu TLS, TLS = STARTTLS.
            SslMode sslMode = spec.TlsMode switch { TlsMode.ImplicitTls => SslMode.SSL, TlsMode.StartTls => SslMode.TLS, _ => SslMode.None };
            System.Security.Cryptography.X509Certificates.X509Certificate2 cert = spec.TlsMode == TlsMode.None
                ? null
                : CertificateHelper.GetTlsCertificate(options with { TlsMode = spec.TlsMode }, log);
            IPBindInfo Bind(System.Net.IPAddress ip) => sslMode == SslMode.None
                ? new IPBindInfo(options.HostName, BindInfoProtocol.TCP, ip, port)
                : new IPBindInfo(options.HostName, BindInfoProtocol.TCP, ip, port, sslMode, cert);

            List<IPBindInfo> bindings = new List<IPBindInfo>();

            // Check if a specific bind address is configured
            System.Net.IPAddress bindAddress = null;
            if (!string.IsNullOrWhiteSpace(options.BindAddress))
            {
                if (!System.Net.IPAddress.TryParse(options.BindAddress, out bindAddress))
                {
                    log.Error("Invalid IMAP bind address configured: {bindAddress}", options.BindAddress);
                    throw new ArgumentException($"Invalid bind address: {options.BindAddress}");
                }
            }

            // Etap 8: bez IPv6 w systemie (kontener, jądro bez IPv6) LumiSoft rzuca SocketException (97) przy bindowaniu
            // [::] i cały IMAP nie wstaje. Wtedy tylko IPv4, jak SMTP i POP3 (BASELINE.md).
            bool useIPv6 = !options.DisableIPv6 && IsIPv6Available();
            if (!options.DisableIPv6 && !useIPv6)
            {
                log.Warning("IPv6 is not available on this system - IMAP server will listen on IPv4 only");
            }

            if (bindAddress != null)
            {
                bindings.Add(Bind(bindAddress));
            }
            else if (options.AllowRemoteConnections)
            {
                if (useIPv6)
                {
                    // Add IPv6 binding first, IPv4 fallback will be handled by the LumiSoft TCP_Server error handling
                    bindings.Add(Bind(System.Net.IPAddress.IPv6Any));
                    // Add IPv4 as fallback in case IPv6 fails
                    bindings.Add(Bind(System.Net.IPAddress.Any));
                }
                else
                {
                    bindings.Add(Bind(System.Net.IPAddress.Any));
                }
            }
            else
            {
                bindings.Add(Bind(System.Net.IPAddress.Loopback));

                if (useIPv6)
                {
                    bindings.Add(Bind(System.Net.IPAddress.IPv6Loopback));
                }
            }

            return bindings;
        }

        private static IPEndPoint[] SafeListeningEndpoints(IMAP_Server server)
        {
            var result = new List<IPEndPoint>();
            try
            {
                foreach (var lp in server.ListeningPoints)
                {
                    try
                    {
                        if (lp.Socket.LocalEndPoint is IPEndPoint ep)
                        {
                            result.Add(ep);
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }

            return result.ToArray();
        }

        /// <summary>Jedna instancja LumiSoft <see cref="IMAP_Server"/> dla jednego listenera.</summary>
        private sealed class RunningImapListener : IRunningListener
        {
            private readonly IMAP_Server server;

            public RunningImapListener(IMAP_Server server)
            {
                this.server = server;
            }

            public bool IsRunning => server.IsRunning && SafeListeningEndpoints(server).Length > 0;

            public IPEndPoint[] Endpoints => server.IsRunning ? SafeListeningEndpoints(server) : Array.Empty<IPEndPoint>();

            public void Stop()
            {
                try
                {
                    server.Stop();
                }
                finally
                {
                    server.Dispose();
                }
            }
        }

        /// <summary>Czy można utworzyć i zbindować gniazdo IPv6 (samo <see cref="System.Net.Sockets.Socket.OSSupportsIPv6"/> nie wystarcza w kontenerach).</summary>
        internal static bool IsIPv6Available()
        {
            if (!System.Net.Sockets.Socket.OSSupportsIPv6)
            {
                return false;
            }

            try
            {
                using var probe = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetworkV6,
                    System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                probe.Bind(new IPEndPoint(System.Net.IPAddress.IPv6Loopback, 0));
                return true;
            }
            catch (System.Net.Sockets.SocketException)
            {
                return false;
            }
        }

        public void Stop()
        {
            listeners.StopProtocol(ListenerProtocol.IMAP);
        }

        private readonly ListenerManager listeners;
        private IOptionsMonitor<ServerOptions> serverOptions;
        private ServerOptions lastStartOptions;
        private readonly IServiceScopeFactory serviceScopeFactory;
        private readonly ScriptingHost scriptingHost;
        private readonly ILogger log = Log.ForContext<ImapServer>();

        private void Logger_WriteLog(object sender, LumiSoft.Net.Log.WriteLogEventArgs e)
        {
            log.Information(e.LogEntry.Text);
        }

        Task IHostedService.StartAsync(CancellationToken cancellationToken)
        {
            this.TryStart();
            return Task.CompletedTask;

        }

        Task IHostedService.StopAsync(CancellationToken cancellationToken)
        {
            Task.Run(() => this.Stop());
            return Task.CompletedTask;
        }
    }
}
