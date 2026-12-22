namespace Huherko.FakeSmtp.Server.Pop3
{
	using System;
	using System.Buffers;
	using System.Collections.Generic;
	using System.IO;
	using System.Linq;
	using System.Net;
	using System.Net.Sockets;
	using System.Text;
	using System.Threading;
	using System.Threading.Tasks;
	using Microsoft.Extensions.Hosting;
	using Microsoft.Extensions.Logging;
	using Microsoft.Extensions.Options;
	using Microsoft.Extensions.DependencyInjection;
	using Huherko.FakeSmtp.Service;
	using Huherko.FakeSmtp.Server.Pop3.CommandHandlers;
	using Huherko.FakeSmtp.Server.Settings;
	using Huherko.FakeSmtp.Data;
	using System.Security.Cryptography.X509Certificates;
	using Huherko.FakeSmtp.Server;
	using System.Net.Security;
	using System.Security.Authentication;
	using Huherko.FakeSmtp.Server.Listeners;

	public class Pop3Server : IHostedService, IDisposable, IListenerHost
	{
		private readonly ListenerManager listenerManager;
		private readonly IOptionsMonitor<ServerOptions> optionsMonitor;
		private readonly ILogger<Pop3Server> logger;
		private readonly IServiceScopeFactory serviceScopeFactory;
		private readonly IServiceProvider serviceProvider; // optional - used to resolve command handlers from DI
		private CancellationTokenSource cts;

		// Optional handler overrides provided as a single dictionary rather than many ctor params
		private readonly IReadOnlyDictionary<string, ICommandHandler> handlerOverrides;

		// Test-friendly constructor (keeps backward compatibility for tests that prefer not to build a service provider)
		public Pop3Server(IOptionsMonitor<ServerOptions> optionsMonitor, ILogger<Pop3Server> logger, IServiceScopeFactory serviceScopeFactory,
			ListenerManager listenerManager = null)
		{
			this.optionsMonitor = optionsMonitor;
			this.logger = logger;
			this.serviceScopeFactory = serviceScopeFactory;
			this.serviceProvider = null;
			this.handlerOverrides = null;

			// Etap 11b (ADR-031): listener domyślny (Pop3Port) i dodatkowe z bazy prowadzi ListenerManager.
			var localAddresses = new LocalAddressProvider();
			this.listenerManager = listenerManager ?? new ListenerManager(new EfListenerStore(serviceScopeFactory), optionsMonitor,
				new ListenerValidator(localAddresses), localAddresses);
			this.listenerManager.RegisterHost(this);
		}

		// DI constructor - accepts IServiceProvider and an optional handler overrides dictionary
		internal Pop3Server(IOptionsMonitor<ServerOptions> optionsMonitor, ILogger<Pop3Server> logger, IServiceScopeFactory serviceScopeFactory, IServiceProvider serviceProvider,
					 IDictionary<string, ICommandHandler> handlerOverrides = null)
		: this(optionsMonitor, logger, serviceScopeFactory, null)
		{
			this.serviceProvider = serviceProvider;

			// capture any handler overrides (may be null)
			this.handlerOverrides = handlerOverrides != null
				? new Dictionary<string, ICommandHandler>(handlerOverrides, StringComparer.OrdinalIgnoreCase)
				: null;
		}

		public int[] ListeningPorts
		{
			get
			{
				try
				{
					var endpoints = listenerManager.GetEndpoints(ListenerProtocol.POP3);
					if (endpoints.Length > 0)
					{
						return endpoints.Select(e => e.Port).Distinct().ToArray();
					}
				}
				catch { }
				
				// If Pop3Port is null, the server is disabled - return empty array
				if (!optionsMonitor.CurrentValue.Pop3Port.HasValue)
				{
					return Array.Empty<int>();
				}
				
				return new[] { optionsMonitor.CurrentValue.Pop3Port.Value };
			}
		}

		public bool IsRunning => listenerManager.IsAnyRunning(ListenerProtocol.POP3);

		public void TryStart()
		{
			// Start in background and don't wait
			_ = StartAsync(CancellationToken.None);
		}

		public void Stop()
		{
			try
			{
				StopAsync(CancellationToken.None).GetAwaiter().GetResult();
			}
			catch { }
		}

		public Task StartAsync(CancellationToken cancellationToken)
		{
			cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

			if (!optionsMonitor.CurrentValue.Pop3Port.HasValue)
			{
				logger.LogInformation("POP3 server disabled - no port configured");
			}

			// Listener domyślny + włączone listenery z bazy; błąd dodatkowego nie blokuje pozostałych (stan Failed).
			listenerManager.StartProtocol(ListenerProtocol.POP3);

			// Jak upstream: błąd startu listenera domyślnego wychodzi z StartAsync.
			Exception defaultError = listenerManager.GetLastException(DefaultListeners.Pop3Id);
			if (defaultError != null)
			{
				throw defaultError;
			}

			return Task.CompletedTask;
		}

		// ---------------------------------------------------------------- IListenerHost (etap 11b, ADR-031)

		ListenerProtocol IListenerHost.Protocol => ListenerProtocol.POP3;

		ListenerSpec IListenerHost.GetDefaultSpec() => DefaultListeners.Pop3(optionsMonitor.CurrentValue);

		IRunningListener IListenerHost.Start(ListenerSpec spec)
		{
			var opts = optionsMonitor.CurrentValue;
			int port = spec.Port;
			TcpListener[] listeners;

			if (spec.BindAddress != null)
			{
				listeners = new[] { spec.BindAddress.AddressFamily == AddressFamily.InterNetworkV6
					? CreateTcpListenerWithDualMode(spec.BindAddress, port)
					: new TcpListener(spec.BindAddress, port) };
			}
			else
			{
				// Listener domyślny: adres dokładnie jak w upstream.
				IPAddress bindAddress = null;
				if (!string.IsNullOrWhiteSpace(opts.BindAddress))
				{
					if (!IPAddress.TryParse(opts.BindAddress, out bindAddress))
					{
						throw new ArgumentException($"Invalid bind address: {opts.BindAddress}");
					}
				}

				if (bindAddress != null)
				{
					listeners = new[] { new TcpListener(bindAddress, port) };
				}
				else if (opts.AllowRemoteConnections)
				{
					listeners = !opts.DisableIPv6
						? TryCreateListenersWithFallback(
							() => new[] { CreateTcpListenerWithDualMode(IPAddress.IPv6Any, port) },
							() => new[] { new TcpListener(IPAddress.Any, port) })
						: new[] { new TcpListener(IPAddress.Any, port) };
				}
				else
				{
					listeners = !opts.DisableIPv6
						? TryCreateListenersWithFallback(
							() => new[] { CreateTcpListenerWithDualMode(IPAddress.IPv6Loopback, port) },
							() => new[] { new TcpListener(IPAddress.Loopback, port) })
						: new[] { new TcpListener(IPAddress.Loopback, port) };
				}
			}

			try
			{
				foreach (var l in listeners)
				{
					l.Start();
				}
			}
			catch
			{
				foreach (var l in listeners)
				{
					try { l.Stop(); } catch { }
				}

				throw;
			}

			// Listener domyślny czyta Pop3TlsMode na bieżąco (jak upstream), dodatkowy ma własny tryb TLS.
			TlsMode? tlsOverride = spec.IsDefault ? null : spec.TlsMode;
			var instanceCts = CancellationTokenSource.CreateLinkedTokenSource(cts?.Token ?? CancellationToken.None);
			foreach (var l in listeners)
			{
				_ = Task.Run(() => AcceptLoopAsync(l, tlsOverride, instanceCts.Token), instanceCts.Token);
			}

			if (spec.IsDefault)
			{
				foreach (var l in listeners)
				{
					try
					{
						if (l.LocalEndpoint is IPEndPoint localEp)
						{
							logger.LogInformation($"POP3 Server is listening on port {localEp.Port} ({localEp.Address}) with TLS mode {opts.Pop3TlsMode}");
						}
					}
					catch { }
				}
			}

			if (Huherko.FakeSmtp.Server.Listeners.PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork(spec, opts))
			{
				// O5 (ADR-041): hasła kont otwartym tekstem w sieci.
				logger.LogWarning("{warning}", Huherko.FakeSmtp.Server.Listeners.PlaintextMailListenerCheck.Warning(spec));
			}

			return new RunningPop3Listener(listeners, instanceCts);
		}

		/// <summary>Zestaw <see cref="TcpListener"/> jednego listenera POP3 z własnym tokenem (stop kończy też jego sesje).</summary>
		private sealed class RunningPop3Listener : IRunningListener
		{
			private readonly TcpListener[] listeners;
			private readonly CancellationTokenSource cancellation;
			private volatile bool running = true;

			public RunningPop3Listener(TcpListener[] listeners, CancellationTokenSource cancellation)
			{
				this.listeners = listeners;
				this.cancellation = cancellation;
			}

			public bool IsRunning => running;

			public IPEndPoint[] Endpoints => running
				? listeners.Select(l => l.LocalEndpoint as IPEndPoint).Where(e => e != null).ToArray()
				: Array.Empty<IPEndPoint>();

			public void Stop()
			{
				if (!running) return;
				running = false;
				try { cancellation.Cancel(); } catch { }
				foreach (var l in listeners)
				{
					try { l.Stop(); } catch { }
				}

				cancellation.Dispose();
			}
		}

		public Task StopAsync(CancellationToken cancellationToken)
		{
			try
			{
				cts?.Cancel();
				listenerManager.StopProtocol(ListenerProtocol.POP3);
			}
			catch { }
			logger.LogInformation("POP3 server stopped");
			return Task.CompletedTask;
		}

		private static readonly TimeSpan AcceptFailureDelay = TimeSpan.FromMilliseconds(100);

		/// <summary>S11-005: a client that never answers the TLS handshake is disconnected after this time.</summary>
		internal TimeSpan TlsHandshakeTimeout { get; set; } = Pop3SessionContext.DefaultTlsHandshakeTimeout;

		private int activeClients;

		/// <summary>Security audit 2026-12 (SA-004): the connection above MaxConnections gets a one-line refusal and is closed.</summary>
		private static async Task RefuseAsync(TcpClient client)
		{
			try
			{
				byte[] refusal = Encoding.ASCII.GetBytes("-ERR Too many connections, try again later\r\n");
				await client.GetStream().WriteAsync(refusal, 0, refusal.Length).ConfigureAwait(false);
			}
			catch (Exception)
			{
				// the client is gone already
			}
			finally
			{
				client.Close();
			}
		}

		private async Task AcceptLoopAsync(TcpListener listener, TlsMode? tlsOverride, CancellationToken cancellationToken)
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				TcpClient client = null;
				try
				{
					client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
					try
					{
						var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
						logger.LogInformation("POP3 accepted TCP connection from {remote}", remote);
					}
					catch { }
					int maxConnections = optionsMonitor.CurrentValue.MaxConnections;
					if (maxConnections > 0 && System.Threading.Volatile.Read(ref activeClients) >= maxConnections)
					{
						logger.LogWarning("Refusing a POP3 connection: {max} concurrent connections reached", maxConnections);
						await RefuseAsync(client).ConfigureAwait(false);
						continue;
					}

					System.Threading.Interlocked.Increment(ref activeClients);
					_ = Task.Run(async () =>
					{
						try
						{
							await HandleClientAsync(client, tlsOverride, cancellationToken).ConfigureAwait(false);
						}
						finally
						{
							System.Threading.Interlocked.Decrement(ref activeClients);
						}
					});
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					// shutting down
				}
				catch (Exception ex)
				{
					logger.LogError(ex, "Error accepting POP3 client");
					client?.Close();

					// S11-006: a lasting error (for example no free file handles) must not spin the CPU and flood the log.
					try
					{
						await Task.Delay(AcceptFailureDelay, cancellationToken).ConfigureAwait(false);
					}
					catch (OperationCanceledException)
					{
						// shutting down
					}
				}
			}
		}

		private async Task HandleClientAsync(TcpClient client, TlsMode? tlsOverride, CancellationToken serverCancellationToken)
		{
			try
			{
				using (client)
				using (var networkStream = client.GetStream())
				{
					Stream activeStream = networkStream;
					StreamWriter writer = new StreamWriter(activeStream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
					StreamReader reader = new StreamReader(activeStream, Encoding.ASCII);

					// Etap 9: bez repozytorium na całą sesję. Każde polecenie otwiera własny zakres DI i liczy widok z bazy (Pop3Command).
					var sessionTokenSource = CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken);
					var ctx = new Pop3SessionContext
					{
						Stream = activeStream,
						Writer = writer,
						Reader = reader,
						Logger = logger,
						Options = tlsOverride.HasValue ? optionsMonitor.CurrentValue with { Pop3TlsMode = tlsOverride.Value } : optionsMonitor.CurrentValue,
						CancellationToken = sessionTokenSource.Token,
						ScopeFactory = this.serviceScopeFactory,
						TlsHandshakeTimeout = TlsHandshakeTimeout,
						RemoteAddress = Huherko.FakeSmtp.Server.Audit.AuditLog.FormatIp(client.Client.RemoteEndPoint)
					};

					// Log session start so E2E runs can be correlated with client connections
					try
					{
						var remoteEp = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
						logger.LogInformation("POP3 session starting. Client address {clientAddress}, Pop3TlsMode: {pop3Tls}", remoteEp, ctx.Options.Pop3TlsMode);
					}
					catch { }

					// session started

					// If implicit TLS is configured for POP3, perform TLS handshake immediately and replace the active stream/reader/writer
					if (ctx.Options.Pop3TlsMode == TlsMode.ImplicitTls)
					{
						try
						{
							var cert = Huherko.FakeSmtp.Server.CertificateHelper.GetTlsCertificate(ctx.Options, Serilog.Log.ForContext<Pop3Server>());
							// Prefer Pop3-specific certificate selection
							// Note: use GetTlsCertificateForPop3 if available to respect Pop3TlsMode
							// (fall back to GetTlsCertificate where needed)
							try
							{
								var pop3Cert = Huherko.FakeSmtp.Server.CertificateHelper.GetTlsCertificateForPop3(ctx.Options, Serilog.Log.ForContext<Pop3Server>());
								if (pop3Cert != null) cert = pop3Cert;
							}
							catch { }
							if (cert == null)
							{
								logger?.LogWarning("POP3 implicit TLS requested but no TLS certificate available");
								// For implicit TLS we must not write plaintext responses (client expects TLS immediately) — close the connection
								return;
							}

							var ssl = new SslStream(networkStream, leaveInnerStreamOpen: false);
							var sslOptions = new SslServerAuthenticationOptions
							{
								ServerCertificate = cert,
								EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
								CertificateRevocationCheckMode = X509RevocationMode.NoCheck
							};

							try
							{
								// Diagnostic file logging for integration test debugging
								using var handshake = CancellationTokenSource.CreateLinkedTokenSource(sessionTokenSource.Token);
								handshake.CancelAfter(TlsHandshakeTimeout);
								await ssl.AuthenticateAsServerAsync(sslOptions, handshake.Token).ConfigureAwait(false);
								logger.LogInformation("POP3 implicit TLS handshake completed for client {clientAddress}", client.Client.RemoteEndPoint);
							}
							catch (Exception ex)
							{
								// Don't attempt to write plaintext to a client that expected TLS; just log and close the connection
								logger?.LogWarning(ex, "POP3 implicit TLS handshake failed");
								return;
							}

							// Swap to SSL stream for the session
							activeStream = ssl;
							writer = new StreamWriter(ssl, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
							reader = new StreamReader(ssl, Encoding.ASCII);

							ctx.Stream = activeStream;
							ctx.Writer = writer;
							ctx.Reader = reader;
							ctx.IsSecure = true;
						}
						catch (Exception ex)
						{
							// Don't attempt to write plaintext to a client that expected TLS; just log and close the connection
							logger?.LogWarning(ex, "POP3 implicit TLS handshake failed");
							return;
						}
					}

					try
					{
						await ctx.WriteLineAsync($"+OK Huherko FakeSMTP POP3 server ready");

						var handlers = CreateHandlers(ctx.Options.Pop3TlsMode);

						while (!sessionTokenSource.Token.IsCancellationRequested)
						{
							var line = await ctx.ReadLineAsync().ConfigureAwait(false);
							// received line
							if (line == null)
								break;
							var parts = line.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
							if (parts.Length == 0)
							{
								// S11-008: an empty line used to end the session with an exception.
								await ctx.WriteLineAsync("-ERR Empty command").ConfigureAwait(false);
								continue;
							}

							var verb = parts[0].ToUpperInvariant();
							var arg = parts.Length > 1 ? parts[1] : null;

							// Dispatch to handler by looking up the verb in the handlers dictionary
							if (!handlers.TryGetValue(verb, out var handler))
							{
								handler = handlers["UNKNOWN"];
							}

							await ExecuteHandlerSafe(handler, ctx, arg, sessionTokenSource.Token).ConfigureAwait(false);
						}
					}
					catch (OperationCanceledException)
					{
						// expected to end session
					}
					catch (Exception ex)
					{
						logger.LogError(ex, "POP3 session error");
					}
					finally
					{
						sessionTokenSource.Cancel();
					}
				}
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "POP3 session setup failed");
			}
		}

		private IDictionary<string, ICommandHandler> CreateHandlers(TlsMode pop3TlsMode)
		{
			// Build handlers dictionary preferring handlerOverrides, then direct construction
			var handlers = new Dictionary<string, ICommandHandler>(StringComparer.OrdinalIgnoreCase)
			{
				{"USER", GetOverrideOrDefault("USER", () => new UserCommand())},
				{"PASS", GetOverrideOrDefault("PASS", () => new PassCommand())},
				{"AUTH", GetOverrideOrDefault("AUTH", () => new AuthCommand())},
				{"STAT", GetOverrideOrDefault("STAT", () => new StatCommand())},
				{"LIST", GetOverrideOrDefault("LIST", () => new ListCommand())},
				{"RETR", GetOverrideOrDefault("RETR", () => new RetrCommand())},
				{"TOP", GetOverrideOrDefault("TOP", () => new TopCommand())},
				{"UIDL", GetOverrideOrDefault("UIDL", () => new UidlCommand())},
				{"DELE", GetOverrideOrDefault("DELE", () => new DeleCommand())},
				{"RSET", GetOverrideOrDefault("RSET", () => new RsetCommand())},
				{"NOOP", GetOverrideOrDefault("NOOP", () => new NoopCommand())},
				{"QUIT", GetOverrideOrDefault("QUIT", () => new QuitCommand())},
			};

			// STLS handler is only registered when StartTls is configured for POP3 (implicit TLS doesn't use the STLS command)
			if (pop3TlsMode == TlsMode.StartTls)
			{
				handlers["STLS"] = GetOverrideOrDefault("STLS", () => new StlsCommand(logger));
			}

			handlers["CAPA"] = GetOverrideOrDefault("CAPA", () => new CapaCommand());
			handlers["UNKNOWN"] = GetOverrideOrDefault("UNKNOWN", () => new UnknownCommand());

			return handlers;
		}

		private ICommandHandler GetOverrideOrDefault(string verb, Func<ICommandHandler> factory)
		{
			if (handlerOverrides != null && handlerOverrides.TryGetValue(verb, out var h))
				return h;
			return factory();
		}

		private async Task ExecuteHandlerSafe(ICommandHandler handler, Pop3SessionContext ctx, string arg, CancellationToken token)
		{
			try
			{
				await handler.ExecuteAsync(ctx, arg, token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				throw; // preserve cancellation signaling
			}
			catch (Exception ex)
			{
				try
				{
					logger.LogError(ex, "POP3 command handler failed");
					await ctx.WriteLineAsync("-ERR Internal server error");
				}
				catch (Exception inner)
				{
					logger.LogError(inner, "POP3 handler error while reporting error");
				}
			}
		}

		public void Dispose()
		{
			try { listenerManager.StopProtocol(ListenerProtocol.POP3); } catch { }
			cts?.Dispose();
		}

		/// <summary>
		/// Tries to create listeners with IPv6, falls back to IPv4 if IPv6 is not supported
		/// </summary>
		private TcpListener[] TryCreateListenersWithFallback(Func<IEnumerable<TcpListener>> primaryFactory, Func<IEnumerable<TcpListener>> fallbackFactory)
		{
			try
			{
				logger.LogDebug("Attempting to create POP3 listeners");
				var primaryListener = primaryFactory();
				return primaryListener.ToArray();
			}
			catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressFamilyNotSupported)
			{
				logger.LogWarning("Error during POP3 listener creation (AddressFamilyNotSupported), falling back to IPv4 only");
			}

			logger.LogInformation("Creating POP3 fallback listeners");
			return fallbackFactory().ToArray();
		}

		/// <summary>
		/// Creates a TcpListener with DualMode enabled for IPv6
		/// </summary>
		private TcpListener CreateTcpListenerWithDualMode(IPAddress address, int port)
		{
			var listener = new TcpListener(address, port);
			try
			{
				listener.Server.DualMode = true;
			}
			catch { }
			return listener;
		}
	}
}
