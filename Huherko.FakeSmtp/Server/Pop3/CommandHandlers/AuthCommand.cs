namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System;
	using System.Text;
	using System.Threading;
	using System.Threading.Tasks;
	using Microsoft.Extensions.DependencyInjection;
	using Microsoft.Extensions.Logging;
	using Huherko.FakeSmtp.Server.Identity;
	using Huherko.FakeSmtp.Server.MailAccess;
	using Huherko.FakeSmtp.Server.Pop3;

	/// <summary>
	/// RA-008: <c>AUTH XOAUTH2</c> (RFC 5034) z tokenem API konta jako tokenem dostępu. Dla kont z wymaganym passkey to jedyna droga
	/// logowania klienta POP3, bo PASS hasłem jest dla nich odrzucany. Inne mechanizmy nie są obsługiwane.
	/// </summary>
	internal class AuthCommand : ICommandHandler
	{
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

			string[] parts = (argument ?? string.Empty).Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length == 0 || !string.Equals(parts[0], XOAuth2Parser.MechanismName, StringComparison.OrdinalIgnoreCase))
			{
				await context.WriteLineAsync("-ERR Unsupported authentication mechanism");
				return;
			}

			string initial = parts.Length > 1 ? parts[1].Trim() : null;
			if (string.IsNullOrEmpty(initial))
			{
				await context.WriteLineAsync("+ ");
				initial = (await context.ReadLineAsync())?.Trim();
			}

			if (initial == "*" || !XOAuth2Parser.TryParseBase64(initial, out string userName, out string token))
			{
				await context.WriteLineAsync(PassCommand.FailedResponse);
				return;
			}

			MailIdentity identity;
			using (var scope = context.ScopeFactory.CreateScope())
			{
				var tokens = scope.ServiceProvider.GetRequiredService<IApiTokenService>();
				var (outcome, loggedIn) = await MailAuthenticator.LoginWithTokenAsync(tokens, userName, token, MailProtocol.Pop3, cancellationToken);
				identity = outcome == MailLoginOutcome.Failed ? null : loggedIn;
			}

			if (identity == null)
			{
				await context.WriteLineAsync(PassCommand.FailedResponse);
				return;
			}

			using (var command = await Pop3Command.OpenAsync(context, identity, cancellationToken))
			{
				if (command.View.Kind == MailViewKind.None)
				{
					await context.WriteLineAsync(PassCommand.FailedResponse);
					return;
				}

				context.Maildrop = Pop3Transaction.Snapshot(command);
				context.MarkedForDeletion.Clear();
				context.Identity = identity;
				context.Logger?.LogInformation("POP3 OAuth2 login succeeded ({ViewKind}, account {UserId}), {Count} messages in maildrop",
					command.View.Kind, identity.UserId, context.Maildrop.Count);
			}

			await context.WriteLineAsync($"+OK maildrop has {context.Maildrop.Count} messages");
		}
	}
}
