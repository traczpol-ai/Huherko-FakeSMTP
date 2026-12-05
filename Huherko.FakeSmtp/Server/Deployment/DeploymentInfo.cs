using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json.Serialization;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Deployment
{
    /// <summary>
    /// Etap 12 (ADR-032): opis instalacji dla skryptów <c>deploy/windows</c>. Wynik komendy
    /// <c>--deployment-info</c>: efektywne listenery (domyślne z ustawień + dodane przez administratora w bazie),
    /// adresy panelu WWW i stan bootstrapu. Bez danych wrażliwych: bez haseł, tokenów, użytkowników i wiadomości.
    /// </summary>
    public static class DeploymentInfoCli
    {
        public const string Arg = "--deployment-info";

        public const int ExitError = 1;
        public const int ExitUsage = 64;
    }

    public sealed class DeploymentInfo
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; init; } = CurrentSchemaVersion;

        public string DataDir { get; init; }

        public string SettingsFile { get; init; }

        /// <summary>Pełna ścieżka bazy SQLite albo <c>null</c> dla bazy w pamięci.</summary>
        public string Database { get; init; }

        /// <summary><c>true</c>: nie ma jeszcze administratora, a <c>/setup</c> i <c>--bootstrap-admin</c> są otwarte.</summary>
        public bool BootstrapOpen { get; init; }

        public string BootstrapTokenFile { get; init; }

        public bool RelayEnabled { get; init; }

        public bool LockSettings { get; init; }

        /// <summary>Ścieżka bazowa panelu (<c>ServerOptions:BasePath</c>), np. <c>/</c> albo <c>/fakesmtp</c>.</summary>
        public string BasePath { get; init; }

        public IReadOnlyList<DeploymentWebEndpoint> Web { get; init; } = Array.Empty<DeploymentWebEndpoint>();

        public IReadOnlyList<DeploymentListener> Listeners { get; init; } = Array.Empty<DeploymentListener>();
    }

    public sealed class DeploymentListener
    {
        public Guid Id { get; init; }

        public string Name { get; init; }

        /// <summary>SMTP, IMAP albo POP3.</summary>
        public string Protocol { get; init; }

        /// <summary>Efektywny adres nasłuchu (literał IP; <c>0.0.0.0</c> / <c>::</c> = wszystkie interfejsy).</summary>
        public string BindAddress { get; init; }

        public int Port { get; init; }

        public bool Enabled { get; init; }

        public string TlsMode { get; init; }

        /// <summary>Listener domyślny wynikający z ustawień (nie z bazy).</summary>
        public bool IsDefault { get; init; }

        /// <summary>Nasłuch tylko na loopbacku: reguła zapory nie jest potrzebna.</summary>
        public bool LoopbackOnly { get; init; }

        /// <summary>Wszystkie interfejsy (<c>0.0.0.0</c> albo <c>::</c>).</summary>
        public bool Wildcard { get; init; }
    }

    public sealed class DeploymentWebEndpoint
    {
        public string Url { get; init; }

        public string Scheme { get; init; }

        /// <summary>Host z URL (<c>*</c>, <c>+</c>, nazwa albo literał IP bez nawiasów).</summary>
        public string Host { get; init; }

        /// <summary>Literał IP, gdy Kestrel binduje konkretny adres; <c>null</c>, gdy wszystkie interfejsy.</summary>
        public string BindAddress { get; init; }

        public int Port { get; init; }

        public bool LoopbackOnly { get; init; }

        public bool Wildcard { get; init; }
    }

    public static class DeploymentInfoBuilder
    {
        public static DeploymentInfo Build(ServerOptions serverOptions, RelayOptions relayOptions, string urls,
            IEnumerable<Listener> storedListeners, bool bootstrapOpen, string dataDir, string settingsFile,
            string databasePath, string bootstrapTokenFile)
        {
            var listeners = new List<DeploymentListener>();
            foreach (ListenerSpec spec in DefaultListeners.All(serverOptions))
            {
                listeners.Add(ToListener(spec));
            }

            foreach (Listener row in storedListeners ?? Enumerable.Empty<Listener>())
            {
                ListenerSpec spec = ListenerManager.ToSpec(row);
                if (spec != null)
                {
                    listeners.Add(ToListener(spec));
                }
            }

            return new DeploymentInfo
            {
                DataDir = dataDir,
                SettingsFile = settingsFile,
                Database = databasePath,
                BootstrapOpen = bootstrapOpen,
                BootstrapTokenFile = bootstrapTokenFile,
                RelayEnabled = relayOptions?.Enabled ?? false,
                LockSettings = serverOptions.LockSettings,
                BasePath = string.IsNullOrEmpty(serverOptions.BasePath) ? "/" : serverOptions.BasePath,
                Web = ParseUrls(urls),
                Listeners = listeners,
            };
        }

        private static DeploymentListener ToListener(ListenerSpec spec)
        {
            IPAddress address = ListenerAddress.Normalize(spec.EffectiveAddress);
            return new DeploymentListener
            {
                Id = spec.Id,
                Name = spec.Name,
                Protocol = spec.Protocol.ToString(),
                BindAddress = address.ToString(),
                Port = spec.Port,
                Enabled = spec.Enabled,
                TlsMode = spec.TlsMode.ToString(),
                IsDefault = spec.IsDefault,
                LoopbackOnly = IPAddress.IsLoopback(address),
                Wildcard = ListenerAddress.IsWildcard(address),
            };
        }

        /// <summary>
        /// Rozkłada <c>Urls</c> (rozdzielone <c>;</c>) tak jak Kestrel: <c>localhost</c> i literały loopback = tylko
        /// lokalnie, <c>*</c>, <c>+</c>, <c>0.0.0.0</c>, <c>[::]</c> i inne nazwy hostów = wszystkie interfejsy,
        /// literał IP = ten adres. Brak portu = 80/443. Niepoprawne wpisy są pomijane.
        /// </summary>
        public static IReadOnlyList<DeploymentWebEndpoint> ParseUrls(string urls)
        {
            var result = new List<DeploymentWebEndpoint>();
            if (string.IsNullOrWhiteSpace(urls))
            {
                return result;
            }

            foreach (string raw in urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                DeploymentWebEndpoint endpoint = ParseUrl(raw);
                if (endpoint != null)
                {
                    result.Add(endpoint);
                }
            }

            return result;
        }

        public static DeploymentWebEndpoint ParseUrl(string url)
        {
            int schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd <= 0)
            {
                return null;
            }

            string scheme = url[..schemeEnd].ToLowerInvariant();
            if (scheme != "http" && scheme != "https")
            {
                return null;
            }

            string rest = url[(schemeEnd + 3)..];
            int slash = rest.IndexOf('/');
            string authority = slash >= 0 ? rest[..slash] : rest;

            string host;
            string portText = null;
            if (authority.StartsWith('['))
            {
                int close = authority.IndexOf(']');
                if (close < 0)
                {
                    return null;
                }

                host = authority[1..close];
                string after = authority[(close + 1)..];
                if (after.StartsWith(':'))
                {
                    portText = after[1..];
                }
                else if (after.Length > 0)
                {
                    return null;
                }
            }
            else
            {
                int colon = authority.LastIndexOf(':');
                host = colon >= 0 ? authority[..colon] : authority;
                portText = colon >= 0 ? authority[(colon + 1)..] : null;
            }

            int port = scheme == "https" ? 443 : 80;
            if (!string.IsNullOrEmpty(portText) && (!int.TryParse(portText, out port) || port < 0 || port > 65535))
            {
                return null;
            }

            if (string.IsNullOrEmpty(host))
            {
                return null;
            }

            bool loopback;
            bool wildcard;
            string bindAddress = null;
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                loopback = true;
                wildcard = false;
            }
            else if (IPAddress.TryParse(host, out IPAddress ip))
            {
                ip = ListenerAddress.Normalize(ip);
                loopback = IPAddress.IsLoopback(ip);
                wildcard = ListenerAddress.IsWildcard(ip);
                bindAddress = wildcard ? null : ip.ToString();
            }
            else
            {
                // *, + i dowolna inna nazwa: Kestrel nasłuchuje na wszystkich interfejsach.
                loopback = false;
                wildcard = true;
            }

            return new DeploymentWebEndpoint
            {
                Url = url,
                Scheme = scheme,
                Host = host,
                BindAddress = bindAddress,
                Port = port,
                LoopbackOnly = loopback,
                Wildcard = wildcard,
            };
        }
    }

    [JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(DeploymentInfo))]
    internal partial class DeploymentInfoSerializationContext : JsonSerializerContext
    {
    }
}
