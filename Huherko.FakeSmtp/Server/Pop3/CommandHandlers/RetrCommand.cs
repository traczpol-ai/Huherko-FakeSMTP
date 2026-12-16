namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System.Threading;
	using System.Threading.Tasks;
	using Huherko.FakeSmtp.Server.Pop3;

	/// <summary>RETR n: treść pobierana przez widok sesji, więc wiadomość spoza zakresu nie zwraca danych (etap 9).</summary>
	internal class RetrCommand : ICommandHandler
	{
		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			using var command = await Pop3Transaction.BeginAsync(context, cancellationToken);
			if (command == null) return;

			var entry = await Pop3Transaction.FindAsync(context, command, argument);
			if (entry == null) return;

			byte[] data = Pop3Transaction.LoadData(command, entry.Id);
			if (data == null)
			{
				await context.WriteLineAsync(Pop3Transaction.NoSuchMessage);
				return;
			}

			await Pop3Transaction.AuditReadAsync(context, command, entry.Id, cancellationToken);
			await context.WriteLineAsync($"+OK {data.LongLength} octets");
			await Huherko.FakeSmtp.Server.Pop3ProtocolHelper.WriteDotStuffedMessageAsync(context.Stream, data, cancellationToken);
		}
	}
}
