using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// O7 (ADR-039): <c>--reset-admin-password --admin-user &lt;login&gt;</c>. Hasło i potwierdzenie wyłącznie ze stdin,
    /// jak w <see cref="AdminBootstrapCli"/> (interaktywnie bez echa; przy przekierowanym stdin dwie linie).
    /// </summary>
    public static class AdminRecoveryCli
    {
        public const string ResetAdminPasswordArg = "--reset-admin-password";

        public static async Task<int> RunAsync(IAdminRecoveryService service, string login, TextReader input,
            TextWriter output, Func<string> readHiddenLine, CancellationToken cancellationToken = default)
        {
            var loginErrors = AdminBootstrapService.ValidateLogin(login);
            if (loginErrors.Count > 0)
            {
                foreach (var e in loginErrors)
                {
                    await output.WriteLineAsync(e);
                }

                await output.WriteLineAsync("Użycie: Huherko.FakeSmtp --reset-admin-password --admin-user <login>   (hasło podaj na stdin)");
                return AdminBootstrapCli.ExitUsage;
            }

            string password;
            string confirm;
            if (readHiddenLine != null)
            {
                await output.WriteAsync($"Nowe hasło dla '{login.Trim()}' ({PasswordPolicy.MinimumLength}+ znaków): ");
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
                await output.WriteLineAsync("Na stdin oczekiwano dwóch linii: hasło i potwierdzenie hasła.");
                return AdminBootstrapCli.ExitInvalid;
            }

            var result = await service.RecoverAsync(login, password, confirm, cancellationToken);
            switch (result.Outcome)
            {
                case AdminRecoveryOutcome.Recovered:
                    await output.WriteLineAsync($"Konto '{login.Trim()}' jest aktywnym administratorem z nowym hasłem "
                        + $"(odblokowane, unieważnione sesje Web: {result.RevokedSessions}). Zdarzenie zapisano w audycie.");
                    return AdminBootstrapCli.ExitOk;
                case AdminRecoveryOutcome.Created:
                    await output.WriteLineAsync($"Utworzono administratora '{login.Trim()}'. Zdarzenie zapisano w audycie.");
                    return AdminBootstrapCli.ExitOk;
                default:
                    await output.WriteLineAsync("Nie zmieniono niczego:");
                    foreach (var e in result.Errors)
                    {
                        await output.WriteLineAsync(" - " + e);
                    }

                    return AdminBootstrapCli.ExitInvalid;
            }
        }
    }
}
