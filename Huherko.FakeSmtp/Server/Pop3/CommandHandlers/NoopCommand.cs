namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System.Threading;
	using System.Threading.Tasks;
	using Huherko.FakeSmtp.Server.Pop3;

	internal class NoopCommand : ICommandHandler
	{
		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			// Też sprawdza, czy konto nadal ma dostęp (etap 9).
			using var command = await Pop3Transaction.BeginAsync(context, cancellationToken);
			if (command == null) return;

			await context.WriteLineAsync("+OK");
		}
	}
}
