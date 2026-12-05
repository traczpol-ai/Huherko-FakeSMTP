using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Server.Listeners
{
    /// <summary>
    /// Etap 11a (GAP wym. 32, 34, ADR-030): transakcyjne zmiany listenerów na prawdziwych gniazdach — walidacja,
    /// start nowego przed stopem starego, ścieżka stop → start → rollback przy tym samym porcie, zajęty port,
    /// błąd zapisu w bazie cofa zmianę w procesie.
    /// </summary>
    public class ListenerManagerTests : IDisposable
    {
        private readonly InMemoryListenerStore store = new();
        private readonly SocketListenerHost host;
        private readonly ListenerManager manager;
        private readonly int defaultPort;

        public ListenerManagerTests()
        {
            defaultPort = ListenerTestPorts.Free();
            var options = ListenerTestPorts.Options(defaultPort);
            host = new SocketListenerHost(options);
            var addresses = new FakeLocalAddresses();
            manager = new ListenerManager(store, new TestOptionsMonitor<ServerOptions>(options), new ListenerValidator(addresses), addresses);
            manager.RegisterHost(host);
            manager.StartProtocol(ListenerProtocol.SMTP);
        }

        public void Dispose() => manager.StopProtocol(ListenerProtocol.SMTP);

        private static ListenerInput Input(int port, string name = "Second", string address = "127.0.0.1", bool? enabled = null, int? version = null) =>
            new() { Name = name, Protocol = "SMTP", BindAddress = address, Port = port, Enabled = enabled, ExpectedVersion = version };

        [Fact]
        public async Task DefaultListenerFromSettings_IsListedAndRunning_AndCannotBeChangedThroughApi()
        {
            var states = await manager.GetStatesAsync();
            var def = states.Should().ContainSingle().Subject;
            def.Id.Should().Be(DefaultListeners.SmtpId);
            def.IsDefault.Should().BeTrue();
            def.ManagedBySettings.Should().BeTrue();
            def.Status.Should().Be("Running");
            def.Port.Should().Be(defaultPort);

            (await manager.UpdateAsync(DefaultListeners.SmtpId, Input(ListenerTestPorts.Free()))).Error.Should().Be(ListenerOperationError.ManagedBySettings);
            (await manager.DeleteAsync(DefaultListeners.SmtpId, null)).Error.Should().Be(ListenerOperationError.ManagedBySettings);
            ListenerTestPorts.Accepts(defaultPort).Should().BeTrue();
        }

        [Fact]
        public async Task Create_StartsSecondPort_AndPersists()
        {
            int port = ListenerTestPorts.Free();
            var result = await manager.CreateAsync(Input(port));

            result.Succeeded.Should().BeTrue(result.Message);
            result.Listener.Status.Should().Be("Running");
            result.Listener.ListeningEndpoints.Should().Equal($"127.0.0.1:{port}");
            store.Rows.Should().ContainSingle(r => r.Port == port && r.Version == 1);
            ListenerTestPorts.Accepts(port).Should().BeTrue();
            ListenerTestPorts.Accepts(defaultPort).Should().BeTrue();
            manager.GetEndpoints(ListenerProtocol.SMTP).Select(e => e.Port).Should().Equal(defaultPort, port);
        }

        [Fact]
        public async Task Create_OnPortOccupiedByAnotherProcess_FailsWithoutSaving()
        {
            using var _ = new Disposer(ListenerTestPorts.Occupy(out int busy));
            var result = await manager.CreateAsync(Input(busy));

            result.Error.Should().Be(ListenerOperationError.StartFailed);
            result.Message.Should().Contain($"127.0.0.1:{busy}").And.Contain("AddressAlreadyInUse");
            store.Rows.Should().BeEmpty();
            (await manager.GetStatesAsync()).Should().ContainSingle("nic nie zostało dodane");
        }

        [Fact]
        public async Task Create_ConflictingWithDefault_IsValidationError_NotBindAttempt()
        {
            var result = await manager.CreateAsync(Input(defaultPort));
            result.Error.Should().Be(ListenerOperationError.Validation);
            result.ValidationErrors["port"][0].Should().Contain(DefaultListeners.SmtpName);
            host.Log.Should().NotContain(l => l.StartsWith("start-failed"));
        }

        [Fact]
        public async Task Update_ToNewPort_StartsNewBeforeStoppingOld()
        {
            int first = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(first));
            int second = ListenerTestPorts.Free();
            host.Log.Clear();

            var result = await manager.UpdateAsync(created.Listener.Id, Input(second, version: 1));

            result.Succeeded.Should().BeTrue(result.Message);
            host.Log.Should().Equal($"start Second {second}", $"stop Second {first}");
            ListenerTestPorts.Accepts(second).Should().BeTrue();
            ListenerTestPorts.Accepts(first).Should().BeFalse();
            store.Rows.Single().Port.Should().Be(second);
            store.Rows.Single().Version.Should().Be(2);
        }

        [Fact]
        public async Task Update_ToBusyPort_KeepsOldListenerRunning()
        {
            int first = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(first));
            using var _ = new Disposer(ListenerTestPorts.Occupy(out int busy));

            var result = await manager.UpdateAsync(created.Listener.Id, Input(busy));

            result.Error.Should().Be(ListenerOperationError.StartFailed);
            result.RolledBack.Should().BeTrue();
            result.Message.Should().Contain("previous configuration is still active");
            ListenerTestPorts.Accepts(first).Should().BeTrue();
            store.Rows.Single().Port.Should().Be(first);
            (await manager.GetStateAsync(created.Listener.Id)).Status.Should().Be("Running");
        }

        [Fact]
        public async Task Update_SameEndpoint_StopsOldFirst_AndRollsBackWhenNewFails()
        {
            int port = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(port));
            host.Log.Clear();
            // Zmiana TLS na tym samym porcie: nowa instancja pada (np. zły certyfikat), stara wraca.
            host.FailStart = spec => spec.TlsMode == Huherko.FakeSmtp.Server.TlsMode.ImplicitTls ? new InvalidOperationException("certificate missing") : null;

            var result = await manager.UpdateAsync(created.Listener.Id, new ListenerInput { Name = "Second", Protocol = "SMTP", BindAddress = "127.0.0.1", Port = port, TlsMode = "ImplicitTls" });

            result.Error.Should().Be(ListenerOperationError.StartFailed);
            result.RolledBack.Should().BeTrue();
            result.Message.Should().Contain("certificate missing");
            host.Log.Should().Equal($"stop Second {port}", "start-failed Second", $"start Second {port}");
            ListenerTestPorts.Accepts(port).Should().BeTrue();
            store.Rows.Single().TlsMode.Should().Be(Huherko.FakeSmtp.Server.TlsMode.None);
            var state = await manager.GetStateAsync(created.Listener.Id);
            state.Status.Should().Be("Running");
            state.TlsMode.Should().Be("None");
        }

        [Fact]
        public async Task Update_SameEndpoint_Succeeds_WithStopThenStart()
        {
            int port = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(port));
            host.Log.Clear();

            var result = await manager.UpdateAsync(created.Listener.Id, new ListenerInput { Name = "Second", Protocol = "SMTP", BindAddress = "127.0.0.1", Port = port, TlsMode = "StartTls" });

            result.Succeeded.Should().BeTrue(result.Message);
            host.Log.Should().Equal($"stop Second {port}", $"start Second {port}");
            result.Listener.TlsMode.Should().Be("StartTls");
        }

        [Fact]
        public async Task Update_NameOnly_DoesNotRestart()
        {
            int port = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(port));
            host.Log.Clear();

            var result = await manager.UpdateAsync(created.Listener.Id, Input(port, name: "Renamed"));

            result.Succeeded.Should().BeTrue();
            host.Log.Should().BeEmpty();
            result.Listener.Name.Should().Be("Renamed");
            result.Listener.Status.Should().Be("Running");
        }

        [Fact]
        public async Task Update_WithStaleVersion_IsConflict_AndChangesNothing()
        {
            int port = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(port));
            (await manager.UpdateAsync(created.Listener.Id, Input(port, name: "V2", version: 1))).Succeeded.Should().BeTrue();

            var stale = await manager.UpdateAsync(created.Listener.Id, Input(ListenerTestPorts.Free(), name: "V3", version: 1));

            stale.Error.Should().Be(ListenerOperationError.VersionConflict);
            stale.Listener.Version.Should().Be(2);
            store.Rows.Single().Name.Should().Be("V2");
            ListenerTestPorts.Accepts(port).Should().BeTrue();
        }

        [Fact]
        public async Task PersistFailure_OnUpdate_RestoresOldInstance()
        {
            int first = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(first));
            int second = ListenerTestPorts.Free();
            store.FailWrites = true;

            var result = await manager.UpdateAsync(created.Listener.Id, Input(second));

            result.Error.Should().Be(ListenerOperationError.PersistFailed);
            result.RolledBack.Should().BeTrue();
            ListenerTestPorts.Accepts(first).Should().BeTrue("stara instancja wróciła");
            ListenerTestPorts.Accepts(second).Should().BeFalse("nowa instancja zatrzymana");
            (await manager.GetStateAsync(created.Listener.Id)).Port.Should().Be(first);
        }

        [Fact]
        public async Task PersistFailure_OnCreate_StopsNewInstance()
        {
            int port = ListenerTestPorts.Free();
            store.FailWrites = true;

            var result = await manager.CreateAsync(Input(port));

            result.Error.Should().Be(ListenerOperationError.PersistFailed);
            ListenerTestPorts.Accepts(port).Should().BeFalse();
            (await manager.GetStatesAsync()).Should().ContainSingle();
        }

        [Fact]
        public async Task PersistFailure_OnDelete_RestartsListener()
        {
            int port = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(port));
            store.FailWrites = true;

            var result = await manager.DeleteAsync(created.Listener.Id, null);

            result.Error.Should().Be(ListenerOperationError.PersistFailed);
            result.RolledBack.Should().BeTrue();
            ListenerTestPorts.Accepts(port).Should().BeTrue();
        }

        [Fact]
        public async Task DisableEnableDelete()
        {
            int port = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(port));

            var disabled = await manager.UpdateAsync(created.Listener.Id, Input(port, enabled: false));
            disabled.Listener.Status.Should().Be("Disabled");
            ListenerTestPorts.Accepts(port).Should().BeFalse();

            var enabled = await manager.UpdateAsync(created.Listener.Id, Input(port, enabled: true));
            enabled.Listener.Status.Should().Be("Running");
            ListenerTestPorts.Accepts(port).Should().BeTrue();

            (await manager.DeleteAsync(created.Listener.Id, 1)).Error.Should().Be(ListenerOperationError.VersionConflict);
            (await manager.DeleteAsync(created.Listener.Id, 3)).Succeeded.Should().BeTrue();
            ListenerTestPorts.Accepts(port).Should().BeFalse();
            store.Rows.Should().BeEmpty();
            (await manager.DeleteAsync(created.Listener.Id, null)).Error.Should().Be(ListenerOperationError.NotFound);
        }

        [Fact]
        public async Task StoppedProtocol_ChangesAreSavedButNotStarted_UntilProtocolStarts()
        {
            manager.StopProtocol(ListenerProtocol.SMTP);
            ListenerTestPorts.Accepts(defaultPort).Should().BeFalse();
            int port = ListenerTestPorts.Free();

            var created = await manager.CreateAsync(Input(port));
            created.Listener.Status.Should().Be("Stopped");
            ListenerTestPorts.Accepts(port).Should().BeFalse();

            manager.StartProtocol(ListenerProtocol.SMTP);
            ListenerTestPorts.Accepts(port).Should().BeTrue("zapisany listener startuje razem z serwerem");
            ListenerTestPorts.Accepts(defaultPort).Should().BeTrue();
        }

        [Fact]
        public async Task StartProtocol_LoadsListenersFromStore_AndOneFailureDoesNotBlockOthers()
        {
            int good = ListenerTestPorts.Free();
            (await manager.CreateAsync(Input(good, name: "Good"))).Succeeded.Should().BeTrue();
            int blocked = ListenerTestPorts.Free();
            (await manager.CreateAsync(Input(blocked, name: "Blocked"))).Succeeded.Should().BeTrue();
            manager.StopProtocol(ListenerProtocol.SMTP);

            using var _ = new Disposer(new System.Net.Sockets.TcpListener(IPAddress.Loopback, blocked).Also(l => l.Start()));
            manager.StartProtocol(ListenerProtocol.SMTP);

            var states = (await manager.GetStatesAsync()).ToDictionary(s => s.Name);
            states["Good"].Status.Should().Be("Running");
            states["Blocked"].Status.Should().Be("Failed");
            states["Blocked"].LastError.Should().Contain("AddressAlreadyInUse");
            states[DefaultListeners.SmtpName].Status.Should().Be("Running");
            manager.IsAnyRunning(ListenerProtocol.SMTP).Should().BeTrue();
        }

        [Fact]
        public async Task Validate_DoesTrialBind_WithoutChangingAnything()
        {
            using var _ = new Disposer(ListenerTestPorts.Occupy(out int busy));
            (await manager.ValidateAsync(null, Input(busy))).Error.Should().Be(ListenerOperationError.StartFailed);
            (await manager.ValidateAsync(null, Input(ListenerTestPorts.Free()))).Succeeded.Should().BeTrue();

            int port = ListenerTestPorts.Free();
            var created = await manager.CreateAsync(Input(port));
            (await manager.ValidateAsync(created.Listener.Id, Input(port, name: "Renamed"))).Succeeded.Should().BeTrue("własny port nie jest konfliktem");
            store.Writes.Should().Be(1);
        }

        [Fact]
        public async Task CheckServerOptions_ReportsDefaultPortConflictsWithDbListeners()
        {
            int port = ListenerTestPorts.Free();
            await manager.CreateAsync(Input(port));
            var proposed = ListenerTestPorts.Options(port);
            (await manager.CheckServerOptionsAsync(proposed)).Should().ContainSingle().Which.Should().Contain("Second");
            (await manager.CheckServerOptionsAsync(proposed with { Port = defaultPort, ImapPort = port })).Should().ContainSingle().Which.Should().Contain("IMAP");
            (await manager.CheckServerOptionsAsync(ListenerTestPorts.Options(defaultPort))).Should().BeEmpty();
        }

        private sealed class Disposer : IDisposable
        {
            private readonly System.Net.Sockets.TcpListener listener;
            public Disposer(System.Net.Sockets.TcpListener listener) => this.listener = listener;
            public void Dispose() => listener.Stop();
        }
    }

    internal static class ObjectExtensions
    {
        public static T Also<T>(this T value, Action<T> action)
        {
            action(value);
            return value;
        }
    }
}
