namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System.Linq;
	using System.Threading;
	using System.Threading.Tasks;
	using Huherko.FakeSmtp.Server.Pop3;

	/// <summary>LIST [n]: tylko wiadomości maildropu nadal w widoku sesji, z numerami z chwili logowania (etap 9).</summary>
	internal class ListCommand : ICommandHandler
	{
		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			using var command = await Pop3Transaction.BeginAsync(context, cancellationToken);
			if (command == null) return;

			if (string.IsNullOrWhiteSpace(argument))
			{
				var available = Pop3Transaction.Available(context, command);
				context.Writer.Write($"+OK {available.Count} messages ({available.Sum(e => e.Size)} octets)\r\n");
				foreach (var entry in available)
				{
					context.Writer.Write($"{entry.Number} {entry.Size}\r\n");
				}

				context.Writer.Write(".\r\n");
				await context.Writer.FlushAsync();
				return;
			}

			var found = await Pop3Transaction.FindAsync(context, command, argument);
			if (found != null)
			{
				await context.WriteLineAsync($"+OK {found.Number} {found.Size}");
			}
		}
	}
}
