namespace Huherko.FakeSmtp.Server.Pop3
{
	/// <summary>
	/// Etap 9: <c>Pop3SecureConnectionRequired</c> było w upstream tylko ustawieniem bez działania. Teraz USER/PASS
	/// bez TLS są odrzucane, a CAPA nie ogłasza USER (RFC 2595 §4).
	/// </summary>
	internal static class Pop3Security
	{
		public const string TlsRequiredResponse = "-ERR [AUTH] A secure connection is required, use STLS first";

		public static bool RequiresTls(Pop3SessionContext context) =>
			context.Options.Pop3SecureConnectionRequired && !context.IsSecure
			&& context.Options.Pop3TlsMode != TlsMode.None;
	}
}
