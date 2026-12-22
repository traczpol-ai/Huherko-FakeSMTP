namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System;
	using System.IO;
	using System.Net.Security;
	using System.Security.Authentication;
	using System.Security.Cryptography.X509Certificates;
	using System.Threading;
	using System.Threading.Tasks;
	using Microsoft.Extensions.Logging;
	using Huherko.FakeSmtp.Server.Pop3;

	internal class StlsCommand : ICommandHandler
	{
		private readonly ILogger logger;

		public StlsCommand(ILogger logger = null)
		{
			this.logger = logger;
		}

		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			// Only allow STLS if POP3 is configured to use STARTTLS
			if (context.Options.Pop3TlsMode != TlsMode.StartTls)
			{
				await context.WriteLineAsync("-ERR STLS not supported");
				return;
			}

			// RFC 2595 §4: STLS tylko w stanie AUTHORIZATION i tylko raz (etap 9).
			if (context.Authenticated || context.IsSecure)
			{
				await context.WriteLineAsync("-ERR STLS not allowed now");
				return;
			}

			// The certificate is checked before "+OK": afterwards the client expects a TLS handshake and not another text line.
			var cert = Huherko.FakeSmtp.Server.CertificateHelper.GetTlsCertificate(context.Options, Serilog.Log.ForContext<StlsCommand>());
			if (cert == null)
			{
				await context.WriteLineAsync("-ERR TLS certificate unavailable");
				return;
			}

			await context.WriteLineAsync("+OK Begin TLS negotiation");

			// Upgrade stream to SSL
			var ssl = new SslStream(context.Stream, leaveInnerStreamOpen: false);
			try
			{
				var sslOptions = new SslServerAuthenticationOptions
				{
					ServerCertificate = cert,
					EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
					CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
				};
				using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				handshake.CancelAfter(context.TlsHandshakeTimeout);
				await ssl.AuthenticateAsServerAsync(sslOptions, handshake.Token);

				context.Stream = ssl; // update session stream to SSL stream
				context.Writer = new StreamWriter(ssl, System.Text.Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
				context.Reader = new StreamReader(ssl, System.Text.Encoding.ASCII);
				context.IsSecure = true;
				// RFC 2595 §4: stan sprzed TLS (np. USER) jest porzucany.
				context.Username = string.Empty;
			}
			catch (Exception ex)
			{
				logger?.LogWarning(ex, "STLS handshake failed");
				// S11-005: the channel is in an undefined state after a failed handshake, so the session ends without a plaintext reply.
				throw new OperationCanceledException("STLS handshake failed", ex);
			}
		}
	}
}
