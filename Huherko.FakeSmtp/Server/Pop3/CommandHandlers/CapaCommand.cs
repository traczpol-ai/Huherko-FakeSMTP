namespace Huherko.FakeSmtp.Server.Pop3.CommandHandlers
{
	using System;
	using System.Threading;
	using System.Threading.Tasks;
	using System.Linq;
	using Microsoft.Extensions.Logging;
	using Huherko.FakeSmtp.Server.Pop3;

	internal class CapaCommand : ICommandHandler
	{
		public Task ExecuteAsync(Pop3SessionContext context, string argument, CancellationToken cancellationToken)
		{
			// Advertise basic capabilities. STLS and UIDL advertised depending on options.
			context.Writer.Write("+OK Capability list follows\r\n");
			// RFC 2595 §4: bez TLS przy wymaganym bezpiecznym połączeniu USER nie jest ogłaszane (etap 9).
			if (!Pop3Security.RequiresTls(context))
			{
				context.Writer.Write("USER\r\n");
				context.Writer.Write("SASL XOAUTH2\r\n");
			}

			context.Writer.Write("TOP\r\n");
			context.Writer.Write("UIDL\r\n");
			context.Writer.Write("RESP-CODES\r\n");
			context.Writer.Write("AUTH-RESP-CODE\r\n");
			// Only advertise STLS for STARTTLS when Pop3TlsMode is explicitly configured for POP3; implicit TLS doesn't use the STLS command
			if (context.Options.Pop3TlsMode == TlsMode.StartTls && !context.IsSecure && !context.Authenticated)
			{
				context.Writer.Write("STLS\r\n");
			}
			context.Writer.Write(".\r\n");
			var flushTask = context.Writer.FlushAsync();
			return flushTask;
		}
	}
}
