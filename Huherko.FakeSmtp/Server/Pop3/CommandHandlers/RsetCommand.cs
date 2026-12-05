namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System.Threading;
	using System.Threading.Tasks;
	using Huherko.FakeSmtp.Server.Pop3;

	/// <summary>RSET: zdejmuje oznaczenia DELE (nic nie zostało jeszcze usunięte, usuwanie dopiero przy QUIT).</summary>
	internal class RsetCommand : ICommandHandler
	{
		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			using var command = await Pop3Transaction.BeginAsync(context, cancellationToken);
			if (command == null) return;

			context.MarkedForDeletion.Clear();
			var available = Pop3Transaction.Available(context, command);
			await context.WriteLineAsync($"+OK maildrop has {available.Count} messages");
		}
	}
}
