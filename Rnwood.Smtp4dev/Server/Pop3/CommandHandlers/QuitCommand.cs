namespace Rnwood.Smtp4dev.Server.Pop3.CommandHandlers
{
	using System;
	using System.Linq;
	using System.Threading;
	using System.Threading.Tasks;
	using Microsoft.Extensions.Logging;
	using Rnwood.Smtp4dev.Server.MailAccess;
	using Rnwood.Smtp4dev.Server.Pop3;

	/// <summary>
	/// QUIT. W stanie TRANSACTION przechodzi do UPDATE (RFC 1939): usuwa wiadomości oznaczone przez DELE, ale tylko gdy
	/// w tej chwili DELE jest nadal włączone, konto nadal ma uprawnienie usuwania, a wiadomość jest nadal w widoku sesji
	/// (etap 9, ADR-026). Usuwanie idzie przez <c>DeleteMessageInScope</c>, więc powiadomienia SignalR trafiają tylko do
	/// użytkowników z tą wiadomością w zakresie (odbiorcy liczeni przed usunięciem).
	/// </summary>
	internal class QuitCommand : ICommandHandler
	{
		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			if (!context.Authenticated || context.MarkedForDeletion.Count == 0)
			{
				await context.WriteLineAsync("+OK Goodbye");
				throw new OperationCanceledException();
			}

			int requested = context.MarkedForDeletion.Count;
			int deleted = 0;
			using (var command = await Pop3Command.OpenAsync(context, context.Identity, cancellationToken))
			{
				var view = command.View;
				if (view.Kind != MailViewKind.None && context.Options.Pop3DeleteEnabled && view.CanDelete)
				{
					foreach (var entry in context.Maildrop.Where(e => context.MarkedForDeletion.Contains(e.Number)))
					{
						Guid id = entry.Id;
						if (command.Messages.Any(m => m.Id == id) && await command.Repository.DeleteMessageInScope(id, view.Principal))
						{
							deleted++;
						}
					}
				}
			}

			context.MarkedForDeletion.Clear();
			context.Logger?.LogInformation("POP3 QUIT: deleted {Deleted} of {Requested} messages marked with DELE (account {UserId})",
				deleted, requested, context.Identity.UserId);

			await context.WriteLineAsync(deleted == requested
				? $"+OK Goodbye, {deleted} messages deleted"
				: $"-ERR some deleted messages not removed ({deleted} of {requested} deleted)");
			throw new OperationCanceledException();
		}
	}
}
