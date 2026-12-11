namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System.Threading;
	using System.Threading.Tasks;
	using Huherko.FakeSmtp.Server.Pop3;

	/// <summary>
	/// DELE n (etap 9, ADR-009, ADR-026): domyślnie wyłączone (<c>Pop3DeleteEnabled</c>). Po włączeniu tylko z uprawnieniem
	/// usuwania (Administrator albo User z <c>CanDeleteMessages</c>) i tylko w zakresie sesji. Zgodnie z RFC 1939 DELE
	/// tylko oznacza wiadomość, usunięcie następuje przy QUIT (RSET cofa oznaczenia). Dla konta User (ADR-059) DELE dotyczy wyłącznie
	/// jego widoku: przy QUIT wiadomość trafia do jego Elementów usuniętych i nie znika innym użytkownikom.
	/// </summary>
	internal class DeleCommand : ICommandHandler
	{
		public const string DisabledResponse = "-ERR Deleting messages over POP3 is disabled on this server";
		public const string DeniedResponse = "-ERR Permission denied: deleting messages is not allowed for this account";

		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			using var command = await Pop3Transaction.BeginAsync(context, cancellationToken);
			if (command == null) return;

			if (!context.Options.Pop3DeleteEnabled)
			{
				await context.WriteLineAsync(DisabledResponse);
				return;
			}

			// ADR-059: konto User usuwa wyłącznie ze swojego widoku (do Elementów usuniętych), więc nie potrzebuje uprawnienia
			// do usuwania z serwera; Administrator nadal usuwa fizycznie i dalej go wymaga.
			if (!command.View.CanDelete && !command.View.UsesUserFolders)
			{
				await context.WriteLineAsync(DeniedResponse);
				return;
			}

			var entry = await Pop3Transaction.FindAsync(context, command, argument);
			if (entry == null) return;

			context.MarkedForDeletion.Add(entry.Number);
			await context.WriteLineAsync($"+OK message {entry.Number} deleted");
		}
	}
}
