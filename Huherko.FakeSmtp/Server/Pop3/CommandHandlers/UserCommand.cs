namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System.Threading;
	using System.Threading.Tasks;
	using Huherko.FakeSmtp.Server.Pop3;

	internal class UserCommand : ICommandHandler
	{
		public Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			// RFC 1939: USER tylko w stanie AUTHORIZATION.
			if (context.Authenticated)
			{
				return context.WriteLineAsync("-ERR Already authenticated");
			}

			if (Pop3Security.RequiresTls(context))
			{
				return context.WriteLineAsync(Pop3Security.TlsRequiredResponse);
			}

			if (string.IsNullOrWhiteSpace(argument))
			{
				return context.WriteLineAsync("-ERR Missing username");
			}

			context.Username = argument.Trim();
			// Ta sama odpowiedź dla każdego loginu: USER nie ujawnia, czy konto istnieje.
			return context.WriteLineAsync("+OK send PASS");
		}
	}
}
