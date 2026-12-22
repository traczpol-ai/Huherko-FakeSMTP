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

                await output.WriteLineAsync("Usage: Huherko.FakeSmtp --reset-admin-password --admin-user <login>   (provide the password on stdin)");
                return AdminBootstrapCli.ExitUsage;
            }

            string password;
            string confirm;
            if (readHiddenLine != null)
            {
                await output.WriteAsync($"New password for '{login.Trim()}' ({PasswordPolicy.MinimumLength}+ characters): ");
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
                return AdminBootstrapCli.ExitInvalid;
            }

            var result = await service.RecoverAsync(login, password, confirm, cancellationToken);
            switch (result.Outcome)
            {
                case AdminRecoveryOutcome.Recovered:
                    await output.WriteLineAsync($"Account '{login.Trim()}' is an active administrator with a new password "
                        + $"(unlocked, revoked Web sessions: {result.RevokedSessions}). The event was recorded in the audit log.");
                    return AdminBootstrapCli.ExitOk;
                case AdminRecoveryOutcome.Created:
                    await output.WriteLineAsync($"Administrator '{login.Trim()}' created. The event was recorded in the audit log.");
                    return AdminBootstrapCli.ExitOk;
                default:
                    await output.WriteLineAsync("Nothing was changed:");
                    foreach (var e in result.Errors)
                    {
                        await output.WriteLineAsync(" - " + e);
                    }

                    return AdminBootstrapCli.ExitInvalid;
            }
        }
    }
}
