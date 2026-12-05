using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Settings;
using Serilog;

namespace Huherko.FakeSmtp.Server.Listeners
{
    /// <summary>
    /// Zarządza wszystkimi instancjami serwerów protokołów (etap 11a, ADR-010, ADR-030, GAP wym. 1, 32–34).
    /// Listener domyślny każdego protokołu pochodzi z <see cref="ServerOptions"/>, dodatkowe z tabeli <c>Listeners</c>.
    /// Każda zmiana przez API jest transakcyjna: walidacja → start nowej instancji (prawdziwy bind) → stop starej →
    /// zapis w bazie; gdy nowa i stara instancja kolidują (ten sam port i nakładający się adres) kolejność to
    /// stop starej → start nowej → przy błędzie ponowny start starej. Błąd zapisu cofa zmianę w procesie.
    /// Wszystkie zmiany są serializowane jednym semaforem.
    /// </summary>
    public sealed class ListenerManager
    {
        private sealed class Runtime
        {
            public ListenerSpec Spec;
            public IRunningListener Handle;
            public ListenerRunState State;
            public Exception LastException;
            public DateTime? ChangedAt;
        }

        private readonly ILogger log = Log.ForContext<ListenerManager>();
        private readonly SemaphoreSlim gate = new(1, 1);
        private readonly object sync = new();
        private readonly Dictionary<ListenerProtocol, IListenerHost> hosts = new();
        private readonly HashSet<ListenerProtocol> startedProtocols = new();
        private readonly Dictionary<Guid, Runtime> runtimes = new();
        private readonly IListenerStore store;
        private readonly IOptionsMonitor<ServerOptions> serverOptions;
        private readonly ListenerValidator validator;
        private readonly ILocalAddressProvider addresses;

        public ListenerManager(IListenerStore store, IOptionsMonitor<ServerOptions> serverOptions, ListenerValidator validator, ILocalAddressProvider addresses)
        {
            this.store = store;
            this.serverOptions = serverOptions;
            this.validator = validator;
            this.addresses = addresses;
        }

        public void RegisterHost(IListenerHost host)
        {
            lock (sync)
            {
                hosts[host.Protocol] = host;
            }
        }

        private IListenerHost HostFor(ListenerProtocol protocol)
        {
            lock (sync)
            {
                return hosts.TryGetValue(protocol, out var host) ? host : null;
            }
        }

        // ---------------------------------------------------------------- start/stop całego protokołu

        /// <summary>
        /// Uruchamia listener domyślny i włączone listenery z bazy dla protokołu. Błąd jednego listenera nie blokuje
        /// pozostałych (stan <see cref="ListenerRunState.Failed"/> z opisem). Błąd odczytu bazy = tylko listener domyślny.
        /// </summary>
        public void StartProtocol(ListenerProtocol protocol)
        {
            IListenerHost host = HostFor(protocol) ?? throw new InvalidOperationException($"No host registered for {protocol}.");
            gate.Wait();
            try
            {
                lock (sync)
                {
                    startedProtocols.Add(protocol);
                }

                var specs = new List<ListenerSpec>();
                ListenerSpec defaultSpec = host.GetDefaultSpec();
                if (defaultSpec != null)
                {
                    specs.Add(defaultSpec);
                }

                try
                {
                    specs.AddRange(store.ListAsync().GetAwaiter().GetResult()
                        .Where(l => string.Equals(l.Protocol, protocol.ToString(), StringComparison.OrdinalIgnoreCase))
                        .Select(ToSpec)
                        .Where(s => s != null));
                }
                catch (Exception e)
                {
                    log.Error(e, "Could not load {protocol} listeners from the database; only the default listener will start", protocol);
                }

                foreach (ListenerSpec spec in specs)
                {
                    if (!spec.Enabled)
                    {
                        SetRuntime(spec, null, ListenerRunState.Disabled, null);
                        continue;
                    }

                    Runtime existing = GetRuntime(spec.Id);
                    if (existing?.Handle?.IsRunning == true)
                    {
                        continue;
                    }

                    StartInstance(host, spec);
                }
            }
            finally
            {
                gate.Release();
            }
        }

        /// <summary>Zatrzymuje wszystkie instancje protokołu (np. zmiana ustawień albo stop z panelu).</summary>
        public void StopProtocol(ListenerProtocol protocol)
        {
            gate.Wait();
            try
            {
                List<Runtime> toStop;
                lock (sync)
                {
                    startedProtocols.Remove(protocol);
                    toStop = runtimes.Values.Where(r => r.Spec.Protocol == protocol).ToList();
                }

                foreach (Runtime runtime in toStop)
                {
                    StopHandle(runtime.Spec, runtime.Handle);
                    SetRuntime(runtime.Spec, null, runtime.State == ListenerRunState.Disabled ? ListenerRunState.Disabled : ListenerRunState.Stopped, null);
                }
            }
            finally
            {
                gate.Release();
            }
        }

        public bool IsProtocolStarted(ListenerProtocol protocol)
        {
            lock (sync)
            {
                return startedProtocols.Contains(protocol);
            }
        }

        public bool IsAnyRunning(ListenerProtocol protocol)
        {
            lock (sync)
            {
                return runtimes.Values.Any(r => r.Spec.Protocol == protocol && r.Handle?.IsRunning == true);
            }
        }

        /// <summary>Punkty nasłuchu protokołu, listener domyślny pierwszy (zgodność z <c>IFakeSmtpServer.ListeningEndpoints</c>).</summary>
        public IPEndPoint[] GetEndpoints(ListenerProtocol protocol)
        {
            lock (sync)
            {
                return runtimes.Values
                    .Where(r => r.Spec.Protocol == protocol && r.Handle?.IsRunning == true)
                    .OrderBy(r => r.Spec.IsDefault ? 0 : 1)
                    .ThenBy(r => r.Spec.Name, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(r => SafeEndpoints(r.Handle))
                    .ToArray();
            }
        }

        public Exception GetLastException(Guid id) => GetRuntime(id)?.LastException;

        // ---------------------------------------------------------------- odczyt

        public async Task<IReadOnlyList<ListenerState>> GetStatesAsync()
        {
            List<Listener> rows = await store.ListAsync();
            var states = new List<ListenerState>();
            foreach (ListenerSpec spec in DefaultSpecsWithHost())
            {
                states.Add(ToState(spec));
            }

            foreach (Listener row in rows)
            {
                ListenerSpec spec = ToSpec(row);
                if (spec != null)
                {
                    states.Add(ToState(spec, row));
                }
            }

            return states;
        }

        public async Task<ListenerState> GetStateAsync(Guid id) =>
            (await GetStatesAsync()).FirstOrDefault(s => s.Id == id);

        // ---------------------------------------------------------------- zmiany (API)

        /// <summary>Walidacja bez zmian: reguły + próbny <c>bind()</c>, gdy adresu nie trzyma już ten sam listener.</summary>
        public async Task<ListenerOperationResult> ValidateAsync(Guid? id, ListenerInput input)
        {
            await gate.WaitAsync();
            try
            {
                List<Listener> rows = await store.ListAsync();
                Guid listenerId = id ?? Guid.Empty;
                if (id.HasValue && DefaultListeners.IsDefaultId(id.Value))
                {
                    return ManagedBySettings();
                }

                if (id.HasValue && rows.All(r => r.Id != id.Value))
                {
                    return NotFound();
                }

                var (errors, spec) = validator.Validate(input, listenerId, OtherSpecs(rows, listenerId), serverOptions.CurrentValue, 0);
                if (errors.Count > 0)
                {
                    return ListenerOperationResult.Invalid(errors);
                }

                string bindError = spec.Enabled ? TrialBind(spec) : null;
                if (bindError != null)
                {
                    return ListenerOperationResult.Fail(ListenerOperationError.StartFailed, bindError);
                }

                return ListenerOperationResult.Ok(ToState(spec));
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task<ListenerOperationResult> CreateAsync(ListenerInput input)
        {
            await gate.WaitAsync();
            try
            {
                List<Listener> rows = await store.ListAsync();
                Guid id = Guid.NewGuid();
                var (errors, spec) = validator.Validate(input, id, OtherSpecs(rows, id), serverOptions.CurrentValue, 1);
                if (errors.Count > 0)
                {
                    return ListenerOperationResult.Invalid(errors);
                }

                IRunningListener handle = null;
                if (spec.Enabled)
                {
                    var (started, error) = StartForChange(spec);
                    if (error != null)
                    {
                        return ListenerOperationResult.Fail(ListenerOperationError.StartFailed, error, rolledBack: true);
                    }

                    handle = started;
                }

                DateTime now = DateTime.UtcNow;
                var row = new Listener
                {
                    Id = id,
                    Name = spec.Name,
                    Protocol = spec.Protocol.ToString(),
                    BindAddress = spec.BindAddress.ToString(),
                    Port = spec.Port,
                    Enabled = spec.Enabled,
                    TlsMode = spec.TlsMode,
                    Version = 1,
                    CreatedAt = now,
                    UpdatedAt = now,
                };

                try
                {
                    await store.AddAsync(row);
                }
                catch (Exception e)
                {
                    log.Error(e, "Saving new listener {name} failed; stopping the instance started for it", spec.Name);
                    StopHandle(spec, handle);
                    return ListenerOperationResult.Fail(ListenerOperationError.PersistFailed, "The listener could not be saved: " + e.Message, rolledBack: true);
                }

                CommitRuntime(spec, handle);
                log.Information("Listener {name} created ({protocol} {endpoint}, enabled: {enabled}, TLS: {tls})",
                    spec.Name, spec.Protocol, spec.EndpointText, spec.Enabled, spec.TlsMode);
                return ListenerOperationResult.Ok(ToState(spec, row));
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task<ListenerOperationResult> UpdateAsync(Guid id, ListenerInput input)
        {
            if (DefaultListeners.IsDefaultId(id))
            {
                return ManagedBySettings();
            }

            await gate.WaitAsync();
            try
            {
                List<Listener> rows = await store.ListAsync();
                Listener row = rows.FirstOrDefault(r => r.Id == id);
                if (row == null)
                {
                    return NotFound();
                }

                if (input?.ExpectedVersion != null && input.ExpectedVersion != row.Version)
                {
                    return VersionConflict(row);
                }

                var (errors, spec) = validator.Validate(input, id, OtherSpecs(rows, id), serverOptions.CurrentValue, row.Version + 1);
                if (errors.Count > 0)
                {
                    return ListenerOperationResult.Invalid(errors);
                }

                ListenerSpec oldSpec = ToSpec(row);
                Runtime runtime = GetRuntime(id);
                IRunningListener oldHandle = runtime?.Handle?.IsRunning == true ? runtime.Handle : null;
                IRunningListener newHandle = oldHandle;
                bool oldStopped = false;

                if (!spec.Enabled)
                {
                    if (oldHandle != null)
                    {
                        StopHandle(oldSpec, oldHandle);
                        oldStopped = true;
                    }

                    newHandle = null;
                }
                else if (oldHandle != null && !spec.RequiresRestartFrom(oldSpec))
                {
                    // Sama nazwa: instancja zostaje.
                }
                else if (oldHandle != null && ListenerAddress.Overlaps(oldSpec.BindAddress, oldSpec.Port, spec.BindAddress, spec.Port))
                {
                    // Ten sam port i nakładający się adres: nowa instancja nie zbinduje się obok starej.
                    StopHandle(oldSpec, oldHandle);
                    oldStopped = true;
                    var (started, error) = StartForChange(spec);
                    if (error != null)
                    {
                        bool restored = RestoreOld(oldSpec);
                        return ListenerOperationResult.Fail(ListenerOperationError.StartFailed,
                            error + (restored ? " The previous configuration is still active." : " The previous configuration could not be restarted either."),
                            ToState(oldSpec, row), restored);
                    }

                    newHandle = started;
                }
                else
                {
                    var (started, error) = StartForChange(spec);
                    if (error != null)
                    {
                        return ListenerOperationResult.Fail(ListenerOperationError.StartFailed,
                            error + (oldHandle != null ? " The previous configuration is still active." : ""), ToState(oldSpec, row), true);
                    }

                    newHandle = started;
                    if (oldHandle != null)
                    {
                        StopHandle(oldSpec, oldHandle);
                        oldStopped = true;
                    }
                }

                Listener updated = new Listener
                {
                    Id = row.Id,
                    Name = spec.Name,
                    Protocol = spec.Protocol.ToString(),
                    BindAddress = spec.BindAddress.ToString(),
                    Port = spec.Port,
                    Enabled = spec.Enabled,
                    TlsMode = spec.TlsMode,
                    Version = row.Version + 1,
                    CreatedAt = row.CreatedAt,
                    UpdatedAt = DateTime.UtcNow,
                };

                try
                {
                    await store.UpdateAsync(updated);
                }
                catch (Exception e)
                {
                    log.Error(e, "Saving listener {name} failed; restoring the previous runtime state", oldSpec.Name);
                    if (newHandle != oldHandle)
                    {
                        StopHandle(spec, newHandle);
                    }

                    bool restored = !oldStopped || RestoreOld(oldSpec);
                    return ListenerOperationResult.Fail(ListenerOperationError.PersistFailed, "The listener could not be saved: " + e.Message,
                        ToState(oldSpec, row), restored);
                }

                spec = spec with { Version = updated.Version };
                CommitRuntime(spec, newHandle);
                log.Information("Listener {oldName} updated: {name} ({protocol} {endpoint}, enabled: {enabled}, TLS: {tls})",
                    oldSpec.Name, spec.Name, spec.Protocol, spec.EndpointText, spec.Enabled, spec.TlsMode);
                return ListenerOperationResult.Ok(ToState(spec, updated));
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task<ListenerOperationResult> DeleteAsync(Guid id, int? expectedVersion)
        {
            if (DefaultListeners.IsDefaultId(id))
            {
                return ManagedBySettings();
            }

            await gate.WaitAsync();
            try
            {
                List<Listener> rows = await store.ListAsync();
                Listener row = rows.FirstOrDefault(r => r.Id == id);
                if (row == null)
                {
                    return NotFound();
                }

                if (expectedVersion != null && expectedVersion != row.Version)
                {
                    return VersionConflict(row);
                }

                ListenerSpec oldSpec = ToSpec(row);
                Runtime runtime = GetRuntime(id);
                IRunningListener oldHandle = runtime?.Handle?.IsRunning == true ? runtime.Handle : null;
                StopHandle(oldSpec, oldHandle);

                try
                {
                    await store.DeleteAsync(id);
                }
                catch (Exception e)
                {
                    log.Error(e, "Deleting listener {name} failed; restarting it", oldSpec.Name);
                    bool restored = oldHandle == null || RestoreOld(oldSpec);
                    return ListenerOperationResult.Fail(ListenerOperationError.PersistFailed, "The listener could not be deleted: " + e.Message,
                        ToState(oldSpec, row), restored);
                }

                lock (sync)
                {
                    runtimes.Remove(id);
                }

                log.Information("Listener {name} deleted ({protocol} {endpoint})", oldSpec.Name, oldSpec.Protocol, oldSpec.EndpointText);
                return ListenerOperationResult.Ok(null);
            }
            finally
            {
                gate.Release();
            }
        }

        /// <summary>
        /// Konflikty proponowanych ustawień (porty i adres listenerów domyślnych) z włączonymi listenerami z bazy.
        /// Używane przez <c>POST /api/server</c> przed zapisem ustawień.
        /// </summary>
        public async Task<IReadOnlyList<string>> CheckServerOptionsAsync(ServerOptions proposed)
        {
            List<Listener> rows = await store.ListAsync();
            var problems = new List<string>();
            foreach (ListenerSpec def in DefaultListeners.All(proposed))
            {
                foreach (ListenerSpec spec in rows.Select(ToSpec).Where(s => s != null && s.Enabled))
                {
                    if (ListenerAddress.Overlaps(def.EffectiveAddress, def.Port, spec.BindAddress, spec.Port))
                    {
                        problems.Add($"{def.Protocol} port {def.Port} conflicts with listener '{spec.Name}' ({spec.Protocol} on {spec.EndpointText}).");
                    }
                }
            }

            return problems;
        }

        // ---------------------------------------------------------------- pomocnicze

        private (IRunningListener Handle, string Error) StartForChange(ListenerSpec spec)
        {
            IListenerHost host = HostFor(spec.Protocol);
            if (host == null || !IsProtocolStarted(spec.Protocol))
            {
                // Serwer protokołu zatrzymany: nie uruchamiamy, ale sprawdzamy, że port jest wolny.
                return (null, TrialBindOrNull(spec));
            }

            try
            {
                IRunningListener handle = host.Start(spec);
                log.Information("{protocol} listener {name} is listening on {endpoints}", spec.Protocol, spec.Name,
                    string.Join(", ", SafeEndpoints(handle).Select(e => e.ToString())));
                return (handle, null);
            }
            catch (Exception e)
            {
                log.Warning(e, "{protocol} listener {name} could not start on {endpoint}", spec.Protocol, spec.Name, spec.EndpointText);
                return (null, $"The listener could not start on {spec.EndpointText}: {Describe(e)}");
            }
        }

        private string TrialBindOrNull(ListenerSpec spec) => spec.Enabled ? TrialBind(spec) : null;

        private string TrialBind(ListenerSpec spec)
        {
            Runtime own = GetRuntime(spec.Id);
            if (own?.Handle?.IsRunning == true && ListenerAddress.Overlaps(own.Spec.BindAddress, own.Spec.Port, spec.BindAddress, spec.Port))
            {
                return null; // adres trzyma ten sam listener
            }

            string error = addresses.TryBind(spec.BindAddress, spec.Port);
            return error == null ? null : $"The address {spec.EndpointText} cannot be bound: {error}";
        }

        private bool RestoreOld(ListenerSpec oldSpec)
        {
            IListenerHost host = HostFor(oldSpec.Protocol);
            try
            {
                IRunningListener handle = host.Start(oldSpec);
                SetRuntime(oldSpec, handle, ListenerRunState.Running, null);
                log.Information("Listener {name} rolled back to {endpoint}", oldSpec.Name, oldSpec.EndpointText);
                return true;
            }
            catch (Exception e)
            {
                log.Error(e, "Rollback of listener {name} to {endpoint} failed", oldSpec.Name, oldSpec.EndpointText);
                SetRuntime(oldSpec, null, ListenerRunState.Failed, e);
                return false;
            }
        }

        private void StartInstance(IListenerHost host, ListenerSpec spec)
        {
            try
            {
                IRunningListener handle = host.Start(spec);
                SetRuntime(spec, handle, ListenerRunState.Running, null);
                if (!spec.IsDefault)
                {
                    log.Information("{protocol} listener {name} is listening on {endpoints} with TLS mode {tlsMode}", spec.Protocol, spec.Name,
                        string.Join(", ", SafeEndpoints(handle).Select(e => e.ToString())), spec.TlsMode);
                }
            }
            catch (Exception e)
            {
                if (!spec.IsDefault)
                {
                    log.Error(e, "{protocol} listener {name} failed to start on {endpoint}", spec.Protocol, spec.Name, spec.EndpointText);
                }

                SetRuntime(spec, null, ListenerRunState.Failed, e);
            }
        }

        private void CommitRuntime(ListenerSpec spec, IRunningListener handle)
        {
            ListenerRunState state = !spec.Enabled ? ListenerRunState.Disabled
                : handle?.IsRunning == true ? ListenerRunState.Running
                : ListenerRunState.Stopped;
            SetRuntime(spec, handle, state, null);
        }

        private void StopHandle(ListenerSpec spec, IRunningListener handle)
        {
            if (handle == null)
            {
                return;
            }

            try
            {
                handle.Stop();
            }
            catch (Exception e)
            {
                log.Warning(e, "Stopping listener {name} failed", spec.Name);
            }
        }

        private Runtime GetRuntime(Guid id)
        {
            lock (sync)
            {
                return runtimes.TryGetValue(id, out var runtime) ? runtime : null;
            }
        }

        private void SetRuntime(ListenerSpec spec, IRunningListener handle, ListenerRunState state, Exception error)
        {
            lock (sync)
            {
                runtimes[spec.Id] = new Runtime
                {
                    Spec = spec,
                    Handle = handle,
                    State = state,
                    LastException = error,
                    ChangedAt = DateTime.UtcNow,
                };
            }
        }

        private IEnumerable<ListenerSpec> DefaultSpecsWithHost()
        {
            List<IListenerHost> registered;
            lock (sync)
            {
                registered = hosts.Values.OrderBy(h => h.Protocol).ToList();
            }

            return registered.Select(h => h.GetDefaultSpec()).Where(s => s != null);
        }

        /// <summary>Wszystkie inne listenery do sprawdzania konfliktów: domyślne SMTP/IMAP/POP3 z ustawień + z bazy.</summary>
        private IEnumerable<ListenerSpec> OtherSpecs(IEnumerable<Listener> rows, Guid excludeId) =>
            DefaultListeners.All(serverOptions.CurrentValue)
                .Select(WithActualPort)
                .Concat(rows.Select(ToSpec).Where(s => s != null))
                .Where(s => s.Id != excludeId)
                .ToList();

        /// <summary>Listener domyślny z portem 0 (przydział przez system) koliduje na porcie, który faktycznie dostał.</summary>
        private ListenerSpec WithActualPort(ListenerSpec spec)
        {
            if (spec.Port != 0)
            {
                return spec;
            }

            Runtime runtime = GetRuntime(spec.Id);
            int actual = runtime?.Handle?.IsRunning == true ? SafeEndpoints(runtime.Handle).Select(e => e.Port).FirstOrDefault() : 0;
            return actual == 0 ? spec : spec with { Port = actual };
        }

        internal static ListenerSpec ToSpec(Listener row)
        {
            if (!Enum.TryParse(row.Protocol, true, out ListenerProtocol protocol) || !ListenerAddress.TryParse(row.BindAddress, out IPAddress address))
            {
                Log.ForContext<ListenerManager>().Warning("Listener {name} in the database has an invalid protocol or address and is ignored", row.Name);
                return null;
            }

            return new ListenerSpec
            {
                Id = row.Id,
                Name = row.Name,
                Protocol = protocol,
                BindAddress = address,
                EffectiveAddress = address,
                Port = row.Port,
                TlsMode = row.TlsMode,
                Enabled = row.Enabled,
                Version = row.Version,
            };
        }

        private ListenerState ToState(ListenerSpec spec, Listener row = null)
        {
            Runtime runtime = GetRuntime(spec.Id);
            ListenerRunState state;
            if (!spec.Enabled)
            {
                state = ListenerRunState.Disabled;
            }
            else if (runtime == null)
            {
                state = ListenerRunState.Stopped;
            }
            else if (runtime.Handle != null && !runtime.Handle.IsRunning && runtime.State == ListenerRunState.Running)
            {
                state = ListenerRunState.Stopped;
            }
            else
            {
                state = runtime.State;
            }

            // Spec w procesie może się różnić od bazy (np. listener domyślny po zmianie ustawień przed restartem).
            return new ListenerState
            {
                Id = spec.Id,
                Name = spec.Name,
                Protocol = spec.Protocol.ToString(),
                BindAddress = (spec.BindAddress ?? spec.EffectiveAddress)?.ToString(),
                Port = spec.Port,
                TlsMode = spec.TlsMode.ToString(),
                Enabled = spec.Enabled,
                IsDefault = spec.IsDefault,
                ManagedBySettings = spec.IsDefault,
                Version = row?.Version ?? spec.Version,
                Status = state.ToString(),
                LastError = runtime?.LastException != null ? Describe(runtime.LastException) : null,
                StatusChangedAt = runtime?.ChangedAt,
                ListeningEndpoints = runtime?.Handle?.IsRunning == true ? SafeEndpoints(runtime.Handle).Select(e => e.ToString()).ToArray() : Array.Empty<string>(),
            };
        }

        private static IPEndPoint[] SafeEndpoints(IRunningListener handle)
        {
            try
            {
                return handle?.Endpoints ?? Array.Empty<IPEndPoint>();
            }
            catch (Exception)
            {
                return Array.Empty<IPEndPoint>();
            }
        }

        private static string Describe(Exception e) =>
            e is System.Net.Sockets.SocketException se ? $"{se.SocketErrorCode} ({se.Message})" : e.Message;

        private static ListenerOperationResult NotFound() =>
            ListenerOperationResult.Fail(ListenerOperationError.NotFound, "Listener not found.");

        private static ListenerOperationResult ManagedBySettings() =>
            ListenerOperationResult.Fail(ListenerOperationError.ManagedBySettings,
                "Default listeners come from Settings (port, bind address, TLS mode). Change them in Settings.");

        private ListenerOperationResult VersionConflict(Listener row) =>
            ListenerOperationResult.Fail(ListenerOperationError.VersionConflict,
                "The listener was changed by someone else. Reload and try again.", ToState(ToSpec(row), row));
    }
}
