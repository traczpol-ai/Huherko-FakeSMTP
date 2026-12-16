namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System;
	using System.Globalization;
	using System.Threading;
	using System.Threading.Tasks;
	using Huherko.FakeSmtp.Server.Pop3;

	/// <summary>
	/// TOP n k (RFC 1939): nagłówki i k pierwszych linii treści. Upstream ogłaszał TOP w CAPA, ale go nie obsługiwał
	/// („Unknown command”). Etap 9: obsługa przez widok sesji, jak RETR.
	/// </summary>
	internal class TopCommand : ICommandHandler
	{
		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			using var command = await Pop3Transaction.BeginAsync(context, cancellationToken);
			if (command == null) return;

			var parts = (argument ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int lines))
			{
				await context.WriteLineAsync("-ERR Usage: TOP msg n");
				return;
			}

			var entry = await Pop3Transaction.FindAsync(context, command, parts[0]);
			if (entry == null) return;

			byte[] data = Pop3Transaction.LoadData(command, entry.Id);
			if (data == null)
			{
				await context.WriteLineAsync(Pop3Transaction.NoSuchMessage);
				return;
			}

			await Pop3Transaction.AuditReadAsync(context, command, entry.Id, cancellationToken);
			await context.WriteLineAsync("+OK top of message follows");
			await Huherko.FakeSmtp.Server.Pop3ProtocolHelper.WriteDotStuffedMessageAsync(context.Stream, Cut(data, lines), cancellationToken);
		}

		/// <summary>Nagłówki, pusta linia i <paramref name="bodyLines"/> linii treści (CRLF albo samo LF).</summary>
		internal static byte[] Cut(byte[] data, int bodyLines)
		{
			int position = 0;
			bool inHeaders = true;
			int remaining = bodyLines;
			while (position < data.Length)
			{
				if (!inHeaders && remaining <= 0)
				{
					break;
				}

				int lineEnd = Array.IndexOf(data, (byte)'\n', position);
				int next = lineEnd < 0 ? data.Length : lineEnd + 1;
				bool isBlank = next - position <= 2 && (data[position] == (byte)'\n' || (data[position] == (byte)'\r' && next - position == 2));
				if (inHeaders)
				{
					if (isBlank)
					{
						inHeaders = false;
					}
				}
				else
				{
					remaining--;
				}

				position = next;
			}

			return data.AsSpan(0, position).ToArray();
		}
	}
}
