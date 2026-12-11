namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System;
	using System.Collections.Generic;
	using System.Linq;
	using System.Threading;
	using System.Threading.Tasks;
	using Microsoft.Extensions.DependencyInjection;
	using Microsoft.Extensions.Logging;
	using Huherko.FakeSmtp.Server.MailAccess;
	using Huherko.FakeSmtp.Server.Pop3;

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
				if (view.UsesUserFolders && context.Options.Pop3DeleteEnabled)
				{
					// ADR-059: indywidualne usunięcie z widoku użytkownika; wiadomość zostaje dla pozostałych uprawnionych.
					var ids = context.Maildrop.Where(e => context.MarkedForDeletion.Contains(e.Number)).Select(e => e.Id).ToList();
					var folderService = command.Scope.ServiceProvider.GetService<Huherko.FakeSmtp.Server.Mail.IUserFolderService>()
						?? new Huherko.FakeSmtp.Server.Mail.UserFolderService(command.DbContext,
							command.Scope.ServiceProvider.GetService<Huherko.FakeSmtp.Server.Acl.IMessageAccessService>() ?? new Huherko.FakeSmtp.Server.Acl.MessageAccessService(command.DbContext));
					var infos = new Dictionary<Guid, Huherko.FakeSmtp.Server.Audit.MessageAuditInfo>();
					foreach (var trashId in ids)
					{
						infos[trashId] = await Huherko.FakeSmtp.Server.Audit.MessageAudit.DescribeAsync(command.Messages, trashId);
					}

					var result = await folderService.TrashAsync(view.Principal, ids);
					deleted = result.Updated.Count;
					foreach (var trashId in result.Updated)
					{
						await command.Audit.RecordAsync(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.MessageTrashed)
							.Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.Message, trashId, infos.GetValueOrDefault(trashId)?.Subject)
							.With("mailbox", infos.GetValueOrDefault(trashId)?.Mailbox)
							.Actor(context.Identity.UserId, context.Identity.UserName)
							.Source(Huherko.FakeSmtp.Server.Audit.AuditChannels.Pop3, context.RemoteAddress));
					}
				}
				else if (view.Kind != MailViewKind.None && context.Options.Pop3DeleteEnabled && view.CanDelete)
				{
					foreach (var entry in context.Maildrop.Where(e => context.MarkedForDeletion.Contains(e.Number)))
					{
						Guid id = entry.Id;
						if (!command.Messages.Any(m => m.Id == id))
						{
							continue;
						}

						var info = await Huherko.FakeSmtp.Server.Audit.MessageAudit.DescribeAsync(command.Messages, id);
						if (await command.Repository.DeleteMessageInScope(id, view.Principal))
						{
							deleted++;
							await command.Audit.RecordAsync(Huherko.FakeSmtp.Server.Audit.MessageAudit.Deleted(id, info)
								.Actor(context.Identity.UserId, context.Identity.UserName)
								.Source(Huherko.FakeSmtp.Server.Audit.AuditChannels.Pop3, context.RemoteAddress));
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
