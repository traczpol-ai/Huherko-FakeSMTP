using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Przy starcie: gdy nie ma administratora, generuje jednorazowy token bootstrapu i informuje,
    /// jak utworzyć administratora. Gdy bootstrap jest zamknięty, usuwa ewentualny stary plik tokenu.
    /// ADR-097: z <see cref="ServerOptions.CreateInitialAdministrator"/> (obrazy Dockera) zamiast tokenu od razu powstaje
    /// konto z wygenerowanym jednorazowym hasłem w pliku.
    /// Sam token nigdy nie jest logowany, tylko ścieżka pliku.
    /// </summary>
    public class BootstrapTokenInitializer : IHostedService
    {
        private readonly IServiceScopeFactory scopeFactory;
        private readonly IBootstrapTokenStore tokenStore;
        private readonly IInitialAdminPasswordFile passwordFile;
        private readonly IOptionsMonitor<ServerOptions> serverOptions;
        private readonly ILogger log = Log.ForContext<BootstrapTokenInitializer>();

        public BootstrapTokenInitializer(IServiceScopeFactory scopeFactory, IBootstrapTokenStore tokenStore,
            IInitialAdminPasswordFile passwordFile, IOptionsMonitor<ServerOptions> serverOptions)
        {
            this.passwordFile = passwordFile;
            this.serverOptions = serverOptions;
            this.scopeFactory = scopeFactory;
            this.tokenStore = tokenStore;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            using var scope = scopeFactory.CreateScope();
            var bootstrap = scope.ServiceProvider.GetRequiredService<IAdminBootstrapService>();

            if (!await bootstrap.IsBootstrapOpenAsync(cancellationToken))
            {
                tokenStore.Invalidate();
                if (await passwordFile.DeleteIfUsedAsync(scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>(), cancellationToken))
                {
                    log.Information("The first administrator has not signed in yet. The one-time password is in the file {passwordFile}",
                        passwordFile.FilePath);
                }

                return;
            }

            if (serverOptions.CurrentValue.CreateInitialAdministrator && await CreateAdministratorAsync(bootstrap, cancellationToken))
            {
                return;
            }

            try
            {
                tokenStore.Generate();
                log.Warning(
                    "No administrator exists. Create one with the command `Huherko.FakeSmtp --bootstrap-admin --admin-user <login>` (password from stdin) " +
                    "or on the /setup page opened on this computer (localhost). From another computer /setup needs the one-time token from the file {tokenFile}",
                    tokenStore.FilePath);
            }
            catch (Exception ex)
            {
                log.Warning("Failed to save the bootstrap token ({error}). Remote /setup is disabled; " +
                            "use the `--bootstrap-admin` CLI or /setup from localhost.", ex.Message);
            }
        }

        private async Task<bool> CreateAdministratorAsync(IAdminBootstrapService bootstrap, CancellationToken cancellationToken)
        {
            try
            {
                var result = await bootstrap.CreateFirstAdministratorWithGeneratedPasswordAsync(AdminBootstrapService.DefaultLogin, "auto", cancellationToken);
                if (result.Succeeded)
                {
                    log.Information("The first administrator {login} was created. The one-time password is in the file {passwordFile}; " +
                                    "it has to be changed at the first sign-in and the file is deleted then",
                        AdminBootstrapService.DefaultLogin, passwordFile.FilePath);
                }

                // Closed: another process created the administrator in the meantime.
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Error("The first administrator was not created, because the file {passwordFile} could not be saved: {error}",
                    passwordFile.FilePath, ex.Message);
                return false;
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
