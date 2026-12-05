namespace Huherko.FakeSmtp.Server.Pop3
{
	using System.Collections.Generic;
	using System.IO;
	using System.Text;
	using System.Threading;
	using System.Threading.Tasks;
	using Microsoft.Extensions.Logging;
	using Microsoft.Extensions.DependencyInjection;
	using Huherko.FakeSmtp.Server.MailAccess;
	using Huherko.FakeSmtp.Server.Settings;

	internal class Pop3SessionContext
	{
		public Stream Stream { get; set; }
		public StreamWriter Writer { get; set; }
		public StreamReader Reader { get; set; }
		/// <summary>Login z USER (stan AUTHORIZATION). Hasło nigdy nie jest trzymane w sesji.</summary>
		public string Username { get; set; }

		/// <summary>Tożsamość z udanego PASS (etap 9, ADR-026). Null = stan AUTHORIZATION.</summary>
		public MailIdentity Identity { get; set; }

		/// <summary>Stan TRANSACTION: udany PASS kontem z bazy (albo anonimowo przy jawnym Pop3AllowAnonymous).</summary>
		public bool Authenticated => Identity != null;

		/// <summary>Maildrop z chwili logowania; numer wiadomości = indeks + 1 przez całą sesję (RFC 1939).</summary>
		public List<Pop3MaildropEntry> Maildrop { get; set; } = new List<Pop3MaildropEntry>();

		/// <summary>Numery oznaczone przez DELE; usuwane dopiero przy QUIT (stan UPDATE), RSET je zdejmuje.</summary>
		public HashSet<int> MarkedForDeletion { get; } = new HashSet<int>();
		public ILogger Logger { get; set; }

		/// <summary>Adres IP klienta (kanoniczny, bez portu) do audit logu (etap 14).</summary>
		public string RemoteAddress { get; set; }
		public ServerOptions Options { get; set; }
		public CancellationToken CancellationToken { get; set; }
		
		// Indicates whether the session is running over a secure TLS channel
		public bool IsSecure { get; set; }

		// Allows handlers to create short-lived DI scopes when they need repository instances with fresh DbContexts
		public IServiceScopeFactory ScopeFactory { get; set; }

		public Task WriteLineAsync(string line)
		{
			Writer.Write(line);
			Writer.Write("\r\n");
			return Writer.FlushAsync();
		}

		public Task WriteAsync(string text)
		{
			Writer.Write(text);
			return Writer.FlushAsync();
		}

		public async Task<string> ReadLineAsync()
		{
			var ms = new MemoryStream();
			int prev = -1;
			var buffer = new byte[1];
			while (!CancellationToken.IsCancellationRequested)
			{
				int read = await Stream.ReadAsync(buffer, 0, 1, CancellationToken).ConfigureAwait(false);
				if (read == 0) return null;
				ms.WriteByte(buffer[0]);
				if (prev == '\r' && buffer[0] == '\n') break;
				prev = buffer[0];
			}
			var bytes = ms.ToArray();
			return System.Text.Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
		}

		public Pop3SessionContext()
		{
			// defaults
			Username = string.Empty;
			IsSecure = false;
		}
	}
}
