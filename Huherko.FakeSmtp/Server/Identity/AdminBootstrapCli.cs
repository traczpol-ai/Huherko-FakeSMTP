using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Bootstrap administratora z wiersza poleceń: <c>--bootstrap-admin --admin-user &lt;login&gt;</c>.
    /// Hasło i potwierdzenie czytane są wyłącznie ze stdin (interaktywnie bez echa; przy
    /// przekierowanym stdin: linia 1 = hasło, linia 2 = potwierdzenie). Nigdy z argumentów,
    /// konfiguracji ani zmiennych środowiskowych, więc nie trafia do historii poleceń ani logów.
    /// </summary>
    public static class AdminBootstrapCli
    {
        public const string BootstrapAdminArg = "--bootstrap-admin";

        public const int ExitOk = 0;
        public const int ExitInvalid = 1;
        public const int ExitClosed = 2;
        public const int ExitUsage = 64;

        /// <summary>
        /// Zwraca kod wyjścia. <c>readHiddenLine</c> czyta linię bez echa (konsola interaktywna);
        /// null oznacza przekierowany stdin, wtedy hasło i potwierdzenie to dwie linie z <c>input</c>.
        /// </summary>
        public static async Task<int> RunAsync(IAdminBootstrapService service, string login, TextReader input,
            TextWriter output, Func<string> readHiddenLine, CancellationToken cancellationToken = default)
        {
            var loginErrors = AdminBootstrapService.ValidateLogin(login);
            if (loginErrors.Count > 0)
            {
                foreach (var e in loginErrors)
                {
                    await output.WriteLineAsync(e);
                }

                await output.WriteLineAsync("Usage: Huherko.FakeSmtp --bootstrap-admin --admin-user <login>   (provide the password on stdin)");
                return ExitUsage;
            }

            if (!await service.IsBootstrapOpenAsync(cancellationToken))
            {
                await output.WriteLineAsync("Administrator bootstrap is closed: an administrator already exists. Nothing was changed.");
                return ExitClosed;
            }

            string password;
            string confirm;
            if (readHiddenLine != null)
            {
                await output.WriteAsync($"Password ({PasswordPolicy.MinimumLength}+ characters): ");
                password = readHiddenLine();
                await output.WriteAsync("Confirm Password: ");
                confirm = readHiddenLine();
            }
            else
            {
                password = await input.ReadLineAsync(cancellationToken);
                confirm = await input.ReadLineAsync(cancellationToken);
            }

            if (password == null || confirm == null)
            {
                await output.WriteLineAsync("Two lines were expected on stdin: the password and its confirmation.");
                return ExitInvalid;
            }

            var result = await service.CreateFirstAdministratorAsync(login, password, confirm, "cli", cancellationToken);
            switch (result.Outcome)
            {
                case BootstrapOutcome.Created:
                    await output.WriteLineAsync($"Administrator '{login.Trim()}' created. Bootstrap has been closed permanently.");
                    return ExitOk;
                case BootstrapOutcome.Closed:
                    await output.WriteLineAsync(string.Join(Environment.NewLine, result.Errors));
                    return ExitClosed;
                default:
                    await output.WriteLineAsync("The administrator was not created:");
                    foreach (var e in result.Errors)
                    {
                        await output.WriteLineAsync(" - " + e);
                    }

                    return ExitInvalid;
            }
        }

        /// <summary>Czyta linię z konsoli bez wyświetlania znaków.</summary>
        public static string ReadHiddenLineFromConsole()
        {
            var sb = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    Console.Error.WriteLine();
                    return sb.ToString();
                }

                if (key.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0)
                    {
                        sb.Length--;
                    }
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    sb.Append(key.KeyChar);
                }
            }
        }
    }
}
