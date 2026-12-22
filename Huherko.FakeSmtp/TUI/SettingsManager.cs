using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.TUI
{
    /// <summary>
    /// Manages reading and writing settings to appsettings.json
    /// </summary>
    public class SettingsManager
    {
        private readonly string settingsPath;
        private readonly IOptionsMonitor<ServerOptions> serverOptionsMonitor;
        private readonly IOptionsMonitor<RelayOptions> relayOptionsMonitor;

        public SettingsManager(IHost host, string dataDir)
        {
            this.serverOptionsMonitor = host.Services.GetRequiredService<IOptionsMonitor<ServerOptions>>();
            this.relayOptionsMonitor = host.Services.GetRequiredService<IOptionsMonitor<RelayOptions>>();
            
            this.settingsPath = Path.Combine(dataDir, "appsettings.json");
        }

        public ServerOptions GetServerOptions() => serverOptionsMonitor.CurrentValue;
        public RelayOptions GetRelayOptions() => relayOptionsMonitor.CurrentValue;

        public async Task SaveSettings(ServerOptions serverOptions, RelayOptions relayOptions)
        {
            await SaveSettings(settingsPath, serverOptions, relayOptions);
        }

        /// <summary>
        /// Replaces the two sections and keeps the others (S11-022: saving removed, for example, DesktopOptions). The file is replaced
        /// in one step, so an interrupted write leaves the old settings.
        /// </summary>
        internal static Task SaveSettings(string path, ServerOptions serverOptions, RelayOptions relayOptions)
        {
            lock (SettingsFileStore.SyncRoot)
            {
                Save(path, serverOptions, relayOptions);
            }

            return Task.CompletedTask;
        }

        private static void Save(string path, ServerOptions serverOptions, RelayOptions relayOptions)
        {
            var root = new JsonObject();
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    root = JsonNode.Parse(existing, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? root;
                }
            }

            root[nameof(ServerOptions)] = JsonSerializer.SerializeToNode(serverOptions);
            root[nameof(RelayOptions)] = JsonSerializer.SerializeToNode(relayOptions);

            SettingsFileStore.Write(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
