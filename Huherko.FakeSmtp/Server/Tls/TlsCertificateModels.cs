using System;
using System.Collections.Generic;

namespace Huherko.FakeSmtp.Server.Tls
{
    /// <summary>Skąd pochodzi certyfikat TLS serwera (ADR-047), w kolejności pierwszeństwa.</summary>
    public static class TlsCertificateSources
    {
        /// <summary>Wgrany przez administratora w Web UI (<c>ServerOptions:TlsManagedCertificate</c>).</summary>
        public const string Uploaded = "Uploaded";

        /// <summary>Magazyn certyfikatów Windows LocalMachine\My (<c>TlsCertificateStoreThumbprint</c>, m.in. z instalatora).</summary>
        public const string Store = "Store";

        /// <summary>Plik wskazany w konfiguracji (<c>TlsCertificate</c> [+ <c>TlsCertificatePrivateKey</c>]).</summary>
        public const string File = "File";

        /// <summary>Samopodpisany certyfikat generowany przez program w katalogu danych.</summary>
        public const string SelfSigned = "SelfSigned";
    }

    /// <summary>Public data of the certificate (no key and no password).</summary>
    public sealed record TlsCertificateDetails
    {
        public string Subject { get; init; }
        public string Issuer { get; init; }
        public string Thumbprint { get; init; }
        public string Sha256Fingerprint { get; init; }
        public string SerialNumber { get; init; }
        public DateTime NotBefore { get; init; }
        public DateTime NotAfter { get; init; }
        public IReadOnlyList<string> DnsNames { get; init; } = Array.Empty<string>();
        public string KeyAlgorithm { get; init; }
        public int? KeySize { get; init; }
        public bool HasPrivateKey { get; init; }
        public bool IsSelfSigned { get; init; }
        public int DaysRemaining { get; init; }
        public bool IsExpired { get; init; }
        public bool ExpiresSoon { get; init; }

        /// <summary>
        /// Whether the host name of the server (ServerOptions:HostName) is in the CN or SAN of the certificate.
        /// </summary>
        public bool MatchesHostName { get; init; }

        /// <summary>Number of intermediate certificates (chain) saved with the certificate.</summary>
        public int ChainCertificates { get; init; }
    }

    /// <summary>State of the TLS certificate for the panel (GET api/admin/tls-certificate).</summary>
    public sealed record TlsCertificateStatus
    {
        /// <summary>
        /// Source of the certificate that the server uses (or will use) for TLS connections: TlsCertificateSources.
        /// </summary>
        public string Source { get; init; }

        public string HostName { get; init; }
        public string TlsMode { get; init; }
        public string Pop3TlsMode { get; init; }

        /// <summary>
        /// Whether the settings can be changed (writable appsettings.json in the data directory, no LockSettings).
        /// </summary>
        public bool CanUpload { get; init; }

        /// <summary>
        /// Whether there is something to return to after the uploaded certificate is removed (always: store, file or
        /// self-signed).
        /// </summary>
        public bool CanRestore { get; init; }

        /// <summary>
        /// Source to which the server returns after "Restore" (when the current certificate was uploaded in the panel).
        /// </summary>
        public string FallbackSource { get; init; }

        public TlsCertificateDetails Certificate { get; init; }

        /// <summary>the panel uses this certificate for https:// addresses (ServerOptions:WebHttps).</summary>
        public bool WebHttps { get; init; }

        /// <summary>http:// requests to the panel are redirected to https:// (ServerOptions:WebHttpsRedirect).</summary>
        public bool WebHttpsRedirect { get; init; }

        /// <summary>
        /// Addresses of the panel from the configuration (ServerOptions:Urls; the argument --urls has priority at the
        /// start).
        /// </summary>
        public string WebUrls { get; init; }

        /// <summary>
        /// Whether the configuration has an https:// address on which the panel can listen after a restart of the
        /// service.
        /// </summary>
        public bool WebHasHttpsUrl { get; init; }

        /// <summary>Error while the certificate was loaded (e.g. missing in the store), without secrets.</summary>
        public string Error { get; init; }

        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    /// <summary>Result of the check or the use of a PFX file.</summary>
    public sealed record TlsCertificateUploadResult
    {
        public bool Valid { get; init; }
        public bool Applied { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public TlsCertificateDetails Certificate { get; init; }

        /// <summary>
        /// State after the change (settings are reloaded in the background, so a GET right after the change can be out
        /// of date).
        /// </summary>
        public TlsCertificateStatus Status { get; init; }
    }

    /// <summary>
    /// Request to change HTTPS for the panel (PUT api/admin/tls-certificate/web). Empty fields = no change.
    /// </summary>
    public sealed record WebHttpsChange
    {
        public bool? Enabled { get; init; }
        public bool? Redirect { get; init; }

        /// <summary>
        /// https:// address to add to Urls when the configuration has none yet (e.g. https://*:443). Needs a restart of
        /// the service.
        /// </summary>
        public string HttpsUrl { get; init; }
    }

    /// <summary>Result of the change of HTTPS for the panel.</summary>
    public sealed record WebHttpsResult
    {
        public bool Applied { get; init; }
        public bool RestartRequired { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public TlsCertificateStatus Status { get; init; }
    }
}
