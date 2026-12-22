using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Przy starcie: gdy nie ma administratora, generuje jednorazowy token bootstrapu i informuje,
    /// jak utworzyć administratora. Gdy bootstrap jest zamknięty, usuwa ewentualny stary plik tokenu.
    /// Sam token nigdy nie jest logowany, tylko ścieżka pliku.
    /// </summary>
    public class BootstrapTokenInitializer : IHostedService
    {
        private readonly IServiceScopeFactory scopeFactory;
        private readonly IBootstrapTokenStore tokenStore;
        private readonly ILogger log = Log.ForContext<BootstrapTokenInitializer>();

        public BootstrapTokenInitializer(IServiceScopeFactory scopeFactory, IBootstrapTokenStore tokenStore)
        {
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

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
