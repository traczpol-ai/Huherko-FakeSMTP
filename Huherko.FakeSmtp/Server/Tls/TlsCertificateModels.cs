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

    /// <summary>Publiczne dane certyfikatu (bez klucza i bez hasła).</summary>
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

        /// <summary>Czy nazwa hosta serwera (<c>ServerOptions:HostName</c>) jest w CN albo SAN certyfikatu.</summary>
        public bool MatchesHostName { get; init; }

        /// <summary>Liczba certyfikatów pośrednich (łańcucha) zapisanych razem z certyfikatem.</summary>
        public int ChainCertificates { get; init; }
    }

    /// <summary>Stan certyfikatu TLS do panelu administratora (GET api/admin/tls-certificate).</summary>
    public sealed record TlsCertificateStatus
    {
        /// <summary>Źródło certyfikatu, którego serwer używa (lub użyje) przy połączeniach TLS: <see cref="TlsCertificateSources"/>.</summary>
        public string Source { get; init; }

        public string HostName { get; init; }
        public string TlsMode { get; init; }
        public string Pop3TlsMode { get; init; }

        /// <summary>Czy ustawienia można zmieniać (zapisywalny appsettings.json w katalogu danych, bez LockSettings).</summary>
        public bool CanUpload { get; init; }

        /// <summary>Czy po usunięciu wgranego certyfikatu jest do czego wrócić (zawsze: magazyn, plik albo samopodpisany).</summary>
        public bool CanRestore { get; init; }

        /// <summary>Źródło, na które serwer wróci po „Przywróć” (gdy obecny certyfikat jest wgrany w panelu).</summary>
        public string FallbackSource { get; init; }

        public TlsCertificateDetails Certificate { get; init; }

        /// <summary>ADR-052: panel WWW korzysta z tego certyfikatu na adresach https:// (ServerOptions:WebHttps).</summary>
        public bool WebHttps { get; init; }

        /// <summary>ADR-052: żądania http:// do panelu są przekierowywane na https:// (ServerOptions:WebHttpsRedirect).</summary>
        public bool WebHttpsRedirect { get; init; }

        /// <summary>Adresy panelu z konfiguracji (ServerOptions:Urls; parametr wiersza poleceń --urls ma pierwszeństwo przy starcie).</summary>
        public string WebUrls { get; init; }

        /// <summary>Czy konfiguracja ma adres https://, na którym panel może słuchać po restarcie usługi.</summary>
        public bool WebHasHttpsUrl { get; init; }

        /// <summary>Błąd wczytania certyfikatu (np. brak w magazynie), bez sekretów.</summary>
        public string Error { get; init; }

        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    /// <summary>Wynik sprawdzenia albo zastosowania pliku PFX.</summary>
    public sealed record TlsCertificateUploadResult
    {
        public bool Valid { get; init; }
        public bool Applied { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public TlsCertificateDetails Certificate { get; init; }

        /// <summary>Stan po zastosowaniu (ustawienia przeładowują się asynchronicznie, więc GET tuż po zmianie może być nieaktualny).</summary>
        public TlsCertificateStatus Status { get; init; }
    }

    /// <summary>Żądanie zmiany HTTPS panelu (PUT api/admin/tls-certificate/web). Pola puste = bez zmiany.</summary>
    public sealed record WebHttpsChange
    {
        public bool? Enabled { get; init; }
        public bool? Redirect { get; init; }

        /// <summary>Adres https:// do dopisania do Urls, gdy konfiguracja jeszcze go nie ma (np. https://*:5443). Wymaga restartu usługi.</summary>
        public string HttpsUrl { get; init; }
    }

    /// <summary>Wynik zmiany HTTPS panelu.</summary>
    public sealed record WebHttpsResult
    {
        public bool Applied { get; init; }
        public bool RestartRequired { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public TlsCertificateStatus Status { get; init; }
    }
}
