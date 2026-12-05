namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System.Threading;
	using System.Threading.Tasks;
	using Microsoft.Extensions.DependencyInjection;
	using Microsoft.Extensions.Logging;
	using Huherko.FakeSmtp.Server.Identity;
	using Huherko.FakeSmtp.Server.MailAccess;
	using Huherko.FakeSmtp.Server.Pop3;

	/// <summary>
	/// PASS kontem z bazy (etap 9, ADR-026): ten sam hasher, normalizacja loginu i wspólna blokada co Web i IMAP.
	/// Konto wyłączone, bez hasła albo z wymuszoną zmianą hasła nie loguje się. Hasła z <c>ServerOptions.Users</c>
	/// nie są sprawdzane. Anonimowo tylko przy jawnym <c>Pop3AllowAnonymous</c>.
	/// </summary>
	internal class PassCommand : ICommandHandler
	{
		public const string FailedResponse = "-ERR [AUTH] Authentication failed";

		public async Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			if (context.Authenticated)
			{
				await context.WriteLineAsync("-ERR Already authenticated");
				return;
			}

			if (Pop3Security.RequiresTls(context))
			{
				await context.WriteLineAsync(Pop3Security.TlsRequiredResponse);
				return;
			}

			string userName = context.Username;
			// RFC 1939: po PASS (udanym czy nie) kolejna próba zaczyna się od USER.
			context.Username = string.Empty;
			if (string.IsNullOrEmpty(userName))
			{
				await context.WriteLineAsync("-ERR Send USER first");
				return;
			}

			if (string.IsNullOrEmpty(argument))
			{
				await context.WriteLineAsync(FailedResponse);
				return;
			}

			MailIdentity identity;
			using (var scope = context.ScopeFactory.CreateScope())
			{
				var accountService = scope.ServiceProvider.GetRequiredService<IAccountService>();
				var dbContext = scope.ServiceProvider.GetRequiredService<Huherko.FakeSmtp.Data.IMessagesRepository>().DbContext;
				var (outcome, loggedIn) = await MailAuthenticator.LoginAsync(accountService, dbContext, userName, argument,
					context.Options, MailProtocol.Pop3, context.RemoteAddress, cancellationToken);
				identity = outcome == MailLoginOutcome.Failed ? null : loggedIn;
			}

			if (identity == null)
			{
				await context.WriteLineAsync(FailedResponse);
				return;
			}

			using (var command = await Pop3Command.OpenAsync(context, identity, cancellationToken))
			{
				if (command.View.Kind == MailViewKind.None)
				{
					await context.WriteLineAsync(FailedResponse);
					return;
				}

				context.Maildrop = Pop3Transaction.Snapshot(command);
				context.MarkedForDeletion.Clear();
				context.Identity = identity;
				context.Logger?.LogInformation("POP3 login succeeded ({ViewKind}, account {UserId}), {Count} messages in maildrop",
					command.View.Kind, identity.UserId, context.Maildrop.Count);
			}

			await context.WriteLineAsync($"+OK maildrop has {context.Maildrop.Count} messages");
		}
	}
}
