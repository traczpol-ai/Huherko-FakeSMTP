using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;

namespace Huherko.FakeSmtp.Tests.Server.Listeners
{
    /// <summary>Magazyn listenerów w pamięci z możliwością wymuszenia błędu zapisu (test rollbacku).</summary>
    internal sealed class InMemoryListenerStore : IListenerStore
    {
        private readonly ConcurrentDictionary<Guid, Listener> rows = new();

        public bool FailWrites { get; set; }

        public int Writes { get; private set; }

        public IReadOnlyCollection<Listener> Rows => rows.Values.ToList();

        public Task<List<Listener>> ListAsync() => Task.FromResult(rows.Values.OrderBy(r => r.CreatedAt).Select(Clone).ToList());

        public Task AddAsync(Listener listener)
        {
            Write();
            rows[listener.Id] = Clone(listener);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(Listener listener)
        {
            Write();
            rows[listener.Id] = Clone(listener);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id)
        {
            Write();
            rows.TryRemove(id, out _);
            return Task.CompletedTask;
        }

        private void Write()
        {
            if (FailWrites)
            {
                throw new InvalidOperationException("simulated database failure");
            }

            Writes++;
        }

        private static Listener Clone(Listener l) => new()
        {
            Id = l.Id, Name = l.Name, Protocol = l.Protocol, BindAddress = l.BindAddress, Port = l.Port, Enabled = l.Enabled,
            TlsMode = l.TlsMode, Version = l.Version, CreatedAt = l.CreatedAt, UpdatedAt = l.UpdatedAt,
        };
    }

    /// <summary>
    /// Host SMTP, który naprawdę binduje <see cref="TcpListener"/> (bez protokołu), więc „port zajęty” i kolejność
    /// stop/start zachowują się jak w prawdziwym serwerze. Zapisuje dziennik operacji.
    /// </summary>
    internal sealed class SocketListenerHost : IListenerHost
    {
        public SocketListenerHost(ServerOptions options)
        {
            Options = options;
        }

        public ServerOptions Options { get; set; }

        public ConcurrentQueue<string> Log { get; } = new();

        /// <summary>Gdy ustawione, kolejne starty rzucają ten wyjątek (np. symulacja błędu certyfikatu).</summary>
        public Func<ListenerSpec, Exception> FailStart { get; set; }

        public ListenerProtocol Protocol => ListenerProtocol.SMTP;

        public ListenerSpec GetDefaultSpec() => DefaultListeners.Smtp(Options) with { BindAddress = IPAddress.Loopback, EffectiveAddress = IPAddress.Loopback };

        public IRunningListener Start(ListenerSpec spec)
        {
            Exception failure = FailStart?.Invoke(spec);
            if (failure != null)
            {
                Log.Enqueue($"start-failed {spec.Name}");
                throw failure;
            }

            var listener = new TcpListener(spec.BindAddress ?? IPAddress.Loopback, spec.Port);
            try
            {
                listener.Start();
            }
            catch (SocketException)
            {
                Log.Enqueue($"start-failed {spec.Name} {spec.Port}");
                throw;
            }

            Log.Enqueue($"start {spec.Name} {((IPEndPoint)listener.LocalEndpoint).Port}");
            return new Running(listener, () => Log.Enqueue($"stop {spec.Name} {spec.Port}"));
        }

        private sealed class Running : IRunningListener
        {
            private readonly TcpListener listener;
            private readonly Action onStop;

            public Running(TcpListener listener, Action onStop)
            {
                this.listener = listener;
                this.onStop = onStop;
            }

            public bool IsRunning { get; private set; } = true;

            public IPEndPoint[] Endpoints => IsRunning ? new[] { (IPEndPoint)listener.LocalEndpoint } : Array.Empty<IPEndPoint>();

            public void Stop()
            {
                if (!IsRunning) return;
                listener.Stop();
                IsRunning = false;
                onStop();
            }
        }
    }

    /// <summary>Adresy lokalne bez zależności od maszyny testowej.</summary>
    internal sealed class FakeLocalAddresses : ILocalAddressProvider
    {
        private readonly LocalAddressProvider real = new();

        public List<IPAddress> Addresses { get; } = new() { IPAddress.Parse("192.0.2.10") };

        public bool IPv6 { get; set; } = true;

        public IReadOnlyCollection<IPAddress> GetLocalAddresses() => Addresses;

        public bool IsIPv6Available() => IPv6;

        public string TryBind(IPAddress address, int port) => real.TryBind(address, port);
    }

    internal static class ListenerTestPorts
    {
        public static int Free()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>Zajmuje port na 127.0.0.1 „obcym” procesem (gniazdo spoza menedżera).</summary>
        public static TcpListener Occupy(out int port)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            port = ((IPEndPoint)l.LocalEndpoint).Port;
            return l;
        }

        public static bool Accepts(int port, string address = "127.0.0.1")
        {
            try
            {
                using var client = new TcpClient();
                return client.ConnectAsync(IPAddress.Parse(address), port).Wait(TimeSpan.FromSeconds(3)) && client.Connected;
            }
            catch (AggregateException)
            {
                return false;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        public static ServerOptions Options(int defaultPort) => new ServerOptions
        {
            Port = defaultPort,
            ImapPort = null,
            Pop3Port = null,
            AllowRemoteConnections = false,
            DisableIPv6 = true,
        };
    }
}
