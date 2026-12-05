namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System.Linq;
	using System.Threading;
	using System.Threading.Tasks;
	using Huherko.FakeSmtp.Server.Pop3;

	/// <summary>STAT: liczba i rozmiar wiadomości maildropu, które są nadal w widoku sesji (etap 9, ADR-026).</summary>
	internal class StatCommand : ICommandHandler
	{
		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			using var command = await Pop3Transaction.BeginAsync(context, cancellationToken);
			if (command == null) return;

			var available = Pop3Transaction.Available(context, command);
			await context.WriteLineAsync($"+OK {available.Count} {available.Sum(e => e.Size)}");
		}
	}
}
