using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Microsoft.Extensions.Options;

namespace Huherko.FakeSmtp.Server.Tls
{
    /// <summary>
    /// ADR-047: zmiana certyfikatu TLS z panelu administratora. Plik PFX jest sprawdzany (hasło, klucz prywatny, typ i
    /// długość klucza, daty ważności, przeznaczenie serverAuth), a następnie zapisywany w katalogu danych
    /// (<c>tls/uploaded-&lt;odcisk&gt;.pfx</c>) BEZ hasła: oryginalne hasło służy tylko do odczytu pliku i nie jest
    /// nigdzie zapisywane ani logowane. Plik chroni ACL katalogu danych (konto usługi + Administratorzy; na Linuksie 0600).
    /// Ścieżka trafia do <c>ServerOptions:TlsManagedCertificate</c> w appsettings.json katalogu danych; zmiana ustawień
    /// restartuje serwery SMTP/IMAP (POP3 bierze certyfikat przy każdym połączeniu TLS).
    /// </summary>
    public class ManagedTlsCertificateService
    {
        public const string Directory = "tls";
        public const string FilePrefix = "uploaded-";
        public const long MaxFileBytes = 256 * 1024;
        public const int ExpiresSoonDays = 30;
        public const int MinRsaKeySize = 2048;

        private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";
        private static readonly Lock SettingsLock = new();

        private readonly IOptionsMonitor<ServerOptions> serverOptions;
        private readonly IHostingEnvironmentHelper hostingEnvironmentHelper;
        private readonly TimeProvider time;

        public ManagedTlsCertificateService(IOptionsMonitor<ServerOptions> serverOptions, IHostingEnvironmentHelper hostingEnvironmentHelper,
            TimeProvider time = null)
        {
            this.serverOptions = serverOptions;
            this.hostingEnvironmentHelper = hostingEnvironmentHelper;
            this.time = time ?? TimeProvider.System;
        }

        private DateTime UtcNow => time.GetUtcNow().UtcDateTime;

        /// <summary>Katalog danych (tam, gdzie appsettings.json edytowany w Web UI) albo null, gdy ustawienia nie są zapisywane.</summary>
        private string DataDir
        {
            get
            {
                string settingsFile = hostingEnvironmentHelper.GetEditableSettingsFilePath();
                return string.IsNullOrEmpty(settingsFile) ? null : Path.GetDirectoryName(Path.GetFullPath(settingsFile));
            }
        }

        public bool CanUpload => hostingEnvironmentHelper.SettingsAreEditable && DataDir != null;

        public string ResolvePath(string managedPath)
        {
            if (string.IsNullOrEmpty(managedPath))
            {
                return null;
            }

            return Path.IsPathRooted(managedPath) || DataDir == null ? Path.GetFullPath(managedPath) : Path.GetFullPath(managedPath, DataDir);
        }

        /// <summary>Stan certyfikatu, którego serwer używa (lub użyje) dla podanych opcji.</summary>
        public TlsCertificateStatus GetStatus(ServerOptions options = null)
        {
            options ??= serverOptions.CurrentValue;
            string source = SourceOf(options);
            string fallback = FallbackSourceOf(options);
            var warnings = new List<string>();
            TlsCertificateDetails details = null;
            string error = null;

            try
            {
                X509Certificate2Collection loaded = LoadForStatus(source, options, out X509Certificate2 cert);
                try
                {
                    if (cert != null)
                    {
                        details = Describe(cert, loaded, options.HostName);
                    }
                    else if (source == TlsCertificateSources.SelfSigned)
                    {
                        warnings.Add("A self-signed certificate will be generated when TLS is first used.");
                    }
                }
                finally
                {
                    DisposeAll(loaded);
                }
            }
            catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException)
            {
                error = $"The certificate could not be read: {e.Message}";
            }

            if (options.TlsMode == TlsMode.None && options.Pop3TlsMode == TlsMode.None && options.ImapTlsMode == TlsMode.None)
            {
                warnings.Add("TLS is turned off for the default SMTP, IMAP and POP3 listeners (Settings > TLS mode). The certificate is used only by listeners with TLS enabled.");
            }

            if (details != null)
            {
                AddValidityWarnings(details, warnings);
            }

            return new TlsCertificateStatus
            {
                Source = source,
                HostName = options.HostName,
                TlsMode = options.TlsMode.ToString(),
                Pop3TlsMode = options.Pop3TlsMode.ToString(),
                CanUpload = CanUpload,
                CanRestore = source == TlsCertificateSources.Uploaded && CanUpload,
                FallbackSource = fallback,
                Certificate = details,
                WebHttps = options.WebHttps,
                WebHttpsRedirect = options.WebHttpsRedirect,
                WebUrls = options.Urls,
                WebHasHttpsUrl = HasHttpsUrl(options.Urls),
                Error = error,
                Warnings = warnings,
            };
        }

        /// <summary>Sprawdza plik PFX bez żadnej zmiany.</summary>
        public TlsCertificateUploadResult Validate(byte[] pfx, string password)
        {
            using var checkedPfx = Check(pfx, password, serverOptions.CurrentValue);
            return checkedPfx.Result;
        }

        /// <summary>
        /// Sprawdza i zapisuje certyfikat oraz ustawia go jako certyfikat serwera. <paramref name="previous"/> to stan sprzed
        /// zmiany (do audytu), <paramref name="status"/> stan po zmianie.
        /// </summary>
        public TlsCertificateUploadResult Apply(byte[] pfx, string password, out TlsCertificateStatus previous, out TlsCertificateStatus status)
        {
            ServerOptions current = serverOptions.CurrentValue;
            previous = GetStatus(current);
            status = null;

            if (!CanUpload)
            {
                throw new InvalidOperationException("Settings are locked or not stored in the data directory.");
            }

            using var checkedPfx = Check(pfx, password, current);
            if (!checkedPfx.Result.Valid)
            {
                return checkedPfx.Result;
            }

            string dataDir = DataDir;
            string tlsDir = Path.Combine(dataDir, Directory);
            CreatePrivateDirectory(tlsDir);

            string thumbprint = checkedPfx.Leaf.Thumbprint;
            string fileName = FilePrefix + thumbprint + ".pfx";
            string fullPath = Path.Combine(tlsDir, fileName);
            string tempPath = Path.Combine(tlsDir, "." + Guid.NewGuid().ToString("N") + ".tmp");

            // Klucz z łańcuchem, bez hasła: hasło przy pliku, który i tak chroni ACL, nie dodaje ochrony, a musiałoby leżeć obok.
            var export = new X509Certificate2Collection { checkedPfx.Leaf };
            foreach (X509Certificate2 extra in checkedPfx.Chain)
            {
                export.Add(extra);
            }

            byte[] bytes = export.Export(X509ContentType.Pkcs12);
            try
            {
                WritePrivateFile(tempPath, bytes);
                File.Move(tempPath, fullPath, overwrite: true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }

            // Kontrola, że serwer wczyta zapisany plik tak samo, jak zrobi to po restarcie.
            using (var reloaded = CertificateHelper.LoadCertificate(fullPath, null))
            {
                if (!reloaded.HasPrivateKey || reloaded.Thumbprint != thumbprint)
                {
                    File.Delete(fullPath);
                    throw new CryptographicException("The saved certificate could not be read back.");
                }
            }

            string relative = Directory + "/" + fileName;
            WriteSetting(relative);
            DeleteOtherUploads(tlsDir, fileName);

            status = GetStatus(current with { TlsManagedCertificate = relative });
            return checkedPfx.Result with { Applied = true };
        }

        public static bool HasHttpsUrl(string urls) =>
            !string.IsNullOrEmpty(urls) && urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        private static readonly System.Text.RegularExpressions.Regex HttpsUrlPattern = new(
            @"^https://(\*|\+|\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9.-]+)(:\d{1,5})?/?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// ADR-052: włącza albo wyłącza HTTPS panelu na certyfikacie serwera i przekierowanie http na https. Włączenie
        /// wymaga certyfikatu, który się wczytuje, nie wygasł i ma klucz; przekierowanie dodatkowo adresu https:// w Urls
        /// (dopisywanego z <paramref name="change"/>.HttpsUrl, wymaga restartu usługi). Nic nie jest zapisywane, gdy
        /// któryś warunek nie jest spełniony. Wyłączenie jest zawsze możliwe (to jest też droga wycofania zmiany).
        /// </summary>
        public WebHttpsResult ApplyWebHttps(WebHttpsChange change, out TlsCertificateStatus previous)
        {
            ServerOptions current = serverOptions.CurrentValue;
            previous = GetStatus(current);
            if (!CanUpload)
            {
                throw new InvalidOperationException("Settings are locked or not stored in the data directory.");
            }

            bool enabled = change.Enabled ?? current.WebHttps;
            bool redirect = change.Redirect ?? current.WebHttpsRedirect;
            if (!enabled)
            {
                redirect = false;
            }

            string urls = current.Urls;
            var errors = new List<string>();
            bool urlsChanged = false;

            if (enabled)
            {
                TlsCertificateStatus check = GetStatus(current);
                if (check.Error != null || check.Certificate == null && check.Source != TlsCertificateSources.SelfSigned)
                {
                    errors.Add(check.Error ?? "The server certificate could not be loaded.");
                }
                else if (check.Certificate != null && (check.Certificate.IsExpired || !check.Certificate.HasPrivateKey))
                {
                    errors.Add(check.Certificate.IsExpired ? "The certificate has expired." : "The certificate has no private key.");
                }

                if (!string.IsNullOrWhiteSpace(change.HttpsUrl))
                {
                    string url = change.HttpsUrl.Trim();
                    if (!HttpsUrlPattern.IsMatch(url))
                    {
                        errors.Add($"'{url}' is not a valid https://host:port address (use * for all interfaces).");
                    }
                    else if (!HasHttpsUrl(urls))
                    {
                        urls = string.IsNullOrWhiteSpace(urls) ? url : urls.TrimEnd(';') + ";" + url;
                        urlsChanged = true;
                    }
                }

                if (redirect && !HasHttpsUrl(urls))
                {
                    errors.Add("The redirect needs an https:// panel address (Urls). Provide one, e.g. https://*:5443; it takes effect after the service restarts.");
                }
            }

            if (errors.Count > 0)
            {
                return new WebHttpsResult { Applied = false, Errors = errors, Status = previous };
            }

            MutateSettings(file =>
            {
                file.WebHttps = enabled;
                file.WebHttpsRedirect = redirect;
                if (urlsChanged)
                {
                    file.Urls = urls;
                }
            });

            ServerOptions next = current with { WebHttps = enabled, WebHttpsRedirect = redirect, Urls = urls };
            return new WebHttpsResult { Applied = true, RestartRequired = urlsChanged, Status = GetStatus(next) };
        }

        /// <summary>Usuwa certyfikat wgrany w panelu; serwer wraca do magazynu, pliku z konfiguracji albo samopodpisanego.</summary>
        public bool Restore(out TlsCertificateStatus previous, out TlsCertificateStatus status)
        {
            ServerOptions current = serverOptions.CurrentValue;
            previous = GetStatus(current);
            status = previous;

            if (!CanUpload)
            {
                throw new InvalidOperationException("Settings are locked or not stored in the data directory.");
            }

            if (string.IsNullOrEmpty(current.TlsManagedCertificate) && !SettingIsSet())
            {
                return false;
            }

            WriteSetting(null);
            DeleteOtherUploads(Path.Combine(DataDir, Directory), null);
            status = GetStatus(current with { TlsManagedCertificate = null });
            return true;
        }

        public static string SourceOf(ServerOptions options)
        {
            if (!string.IsNullOrEmpty(options.TlsManagedCertificate))
            {
                return TlsCertificateSources.Uploaded;
            }

            return FallbackSourceOf(options);
        }

        private static string FallbackSourceOf(ServerOptions options)
        {
            if (!string.IsNullOrEmpty(options.TlsCertificateStoreThumbprint))
            {
                return TlsCertificateSources.Store;
            }

            return string.IsNullOrEmpty(options.TlsCertificate) ? TlsCertificateSources.SelfSigned : TlsCertificateSources.File;
        }

        private sealed class CheckedPfx : IDisposable
        {
            public TlsCertificateUploadResult Result { get; set; }
            public X509Certificate2 Leaf { get; set; }
            public List<X509Certificate2> Chain { get; } = new();
            public X509Certificate2Collection All { get; set; }

            public void Dispose() => DisposeAll(All);
        }

        private CheckedPfx Check(byte[] pfx, string password, ServerOptions options)
        {
            var result = new CheckedPfx();
            var errors = new List<string>();
            var warnings = new List<string>();

            TlsCertificateUploadResult Fail(string message)
            {
                errors.Add(message);
                return new TlsCertificateUploadResult { Valid = false, Errors = errors, Warnings = warnings };
            }

            if (pfx == null || pfx.Length == 0)
            {
                result.Result = Fail("Select a PFX (.pfx / .p12) file.");
                return result;
            }

            if (pfx.Length > MaxFileBytes)
            {
                result.Result = Fail($"The file is too large (limit {MaxFileBytes / 1024} KB).");
                return result;
            }

            X509ContentType contentType;
            try
            {
                contentType = X509Certificate2.GetCertContentType(pfx);
            }
            catch (CryptographicException)
            {
                contentType = X509ContentType.Unknown;
            }

            if (contentType != X509ContentType.Pkcs12)
            {
                result.Result = Fail("The file is not a PFX/PKCS#12 certificate with a private key.");
                return result;
            }

            try
            {
                result.All = X509CertificateLoader.LoadPkcs12Collection(pfx, string.IsNullOrEmpty(password) ? null : password,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
            }
            catch (CryptographicException)
            {
                // Bez treści wyjątku: komunikat nie może podpowiadać nic o haśle.
                result.Result = Fail("The password is incorrect or the PFX file is damaged.");
                return result;
            }

            var withKey = result.All.Where(c => c.HasPrivateKey).ToList();
            if (withKey.Count == 0)
            {
                result.Result = Fail("The PFX file does not contain a private key.");
                return result;
            }

            result.Leaf = withKey.FirstOrDefault(AllowsServerAuth) ?? withKey[0];
            if (withKey.Count > 1)
            {
                warnings.Add($"The file contains {withKey.Count} certificates with a private key; using {result.Leaf.Subject} ({result.Leaf.Thumbprint}).");
            }

            result.Chain.AddRange(result.All.Where(c => !c.HasPrivateKey && c.Thumbprint != result.Leaf.Thumbprint));

            X509Certificate2 leaf = result.Leaf;
            using (RSA rsa = leaf.GetRSAPrivateKey())
            using (ECDsa ecdsa = rsa == null ? leaf.GetECDsaPrivateKey() : null)
            {
                if (rsa == null && ecdsa == null)
                {
                    errors.Add("Unsupported key type. Use an RSA (2048 bits or more) or ECDSA certificate.");
                }
                else if (rsa != null && rsa.KeySize < MinRsaKeySize)
                {
                    errors.Add($"The RSA key is too short ({rsa.KeySize} bits, at least {MinRsaKeySize} required).");
                }
            }

            DateTime now = UtcNow;
            if (leaf.NotAfter.ToUniversalTime() <= now)
            {
                errors.Add($"The certificate expired on {leaf.NotAfter.ToUniversalTime():yyyy-MM-dd HH:mm} UTC.");
            }

            if (leaf.NotBefore.ToUniversalTime() > now)
            {
                errors.Add($"The certificate is not valid yet (valid from {leaf.NotBefore.ToUniversalTime():yyyy-MM-dd HH:mm} UTC).");
            }

            if (!AllowsServerAuth(leaf))
            {
                errors.Add("The certificate is not meant for TLS servers (Extended Key Usage has no Server Authentication).");
            }

            var keyUsage = leaf.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
            if (keyUsage != null && (keyUsage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.KeyAgreement)) == 0)
            {
                warnings.Add("Key Usage does not allow digital signature or key encipherment; TLS clients may reject the certificate.");
            }

            TlsCertificateDetails details = Describe(leaf, result.All, options.HostName);
            if (errors.Count == 0)
            {
                AddValidityWarnings(details, warnings);
                if (options.TlsMode == TlsMode.None && options.Pop3TlsMode == TlsMode.None && options.ImapTlsMode == TlsMode.None)
                {
                    warnings.Add("TLS is turned off for the default SMTP, IMAP and POP3 listeners. Turn it on in Settings to use this certificate.");
                }
            }

            result.Result = new TlsCertificateUploadResult
            {
                Valid = errors.Count == 0,
                Errors = errors,
                Warnings = warnings,
                Certificate = details,
            };
            return result;
        }

        private static void DisposeAll(X509Certificate2Collection collection)
        {
            if (collection != null)
            {
                foreach (X509Certificate2 c in collection)
                {
                    c.Dispose();
                }
            }
        }

        private static bool AllowsServerAuth(X509Certificate2 cert)
        {
            var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
            return eku == null || eku.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == ServerAuthOid || o.Value == "2.5.29.37.0");
        }

        private void AddValidityWarnings(TlsCertificateDetails details, List<string> warnings)
        {
            if (details.IsExpired)
            {
                warnings.Add($"The certificate expired on {details.NotAfter:yyyy-MM-dd} (UTC).");
            }
            else if (details.ExpiresSoon)
            {
                warnings.Add($"The certificate expires in {details.DaysRemaining} day(s), on {details.NotAfter:yyyy-MM-dd} (UTC).");
            }

            if (!details.MatchesHostName)
            {
                warnings.Add("The server host name is not in the certificate (CN/SAN). Clients that check the name will reject the connection.");
            }

            if (details.IsSelfSigned)
            {
                warnings.Add("The certificate is self-signed. Clients must trust it explicitly.");
            }
        }

        private TlsCertificateDetails Describe(X509Certificate2 cert, X509Certificate2Collection all, string hostName)
        {
            var dnsNames = new List<string>();
            var san = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
            if (san != null)
            {
                dnsNames.AddRange(san.EnumerateDnsNames());
            }

            string cn = cert.GetNameInfo(X509NameType.SimpleName, false);
            DateTime notAfter = cert.NotAfter.ToUniversalTime();
            DateTime now = UtcNow;
            int days = (int)Math.Floor((notAfter - now).TotalDays);
            string keyAlgorithm = cert.PublicKey.Oid?.FriendlyName ?? cert.PublicKey.Oid?.Value;
            int? keySize = cert.PublicKey.GetRSAPublicKey()?.KeySize ?? cert.PublicKey.GetECDsaPublicKey()?.KeySize;

            return new TlsCertificateDetails
            {
                Subject = cert.Subject,
                Issuer = cert.Issuer,
                Thumbprint = cert.Thumbprint,
                Sha256Fingerprint = Convert.ToHexString(cert.GetCertHash(HashAlgorithmName.SHA256)),
                SerialNumber = cert.SerialNumber,
                NotBefore = cert.NotBefore.ToUniversalTime(),
                NotAfter = notAfter,
                DnsNames = dnsNames,
                KeyAlgorithm = keyAlgorithm,
                KeySize = keySize,
                HasPrivateKey = cert.HasPrivateKey,
                IsSelfSigned = cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData),
                DaysRemaining = Math.Max(days, 0),
                IsExpired = notAfter <= now,
                ExpiresSoon = notAfter > now && notAfter - now < TimeSpan.FromDays(ExpiresSoonDays),
                MatchesHostName = MatchesHostName(hostName, cn, dnsNames),
                ChainCertificates = all == null ? 0 : all.Count(c => c.Thumbprint != cert.Thumbprint && !c.HasPrivateKey),
            };
        }

        public static bool MatchesHostName(string hostName, string commonName, IEnumerable<string> dnsNames)
        {
            if (string.IsNullOrWhiteSpace(hostName))
            {
                return false;
            }

            var names = dnsNames.Any() ? dnsNames : new[] { commonName };
            foreach (string name in names.Where(n => !string.IsNullOrEmpty(n)))
            {
                if (string.Equals(name, hostName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                // Symbol wieloznaczny tylko na pierwszej etykiecie (RFC 6125): *.example.com pasuje do a.example.com.
                if (name.StartsWith("*.", StringComparison.Ordinal))
                {
                    int dot = hostName.IndexOf('.');
                    if (dot > 0 && string.Equals(hostName[(dot + 1)..], name[2..], StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Wczytuje certyfikat bieżącego źródła tylko do podglądu (klucz efemeryczny, nic nie zostaje w magazynach).</summary>
        private X509Certificate2Collection LoadForStatus(string source, ServerOptions options, out X509Certificate2 cert)
        {
            cert = null;
            const X509KeyStorageFlags flags = X509KeyStorageFlags.EphemeralKeySet;
            switch (source)
            {
                case TlsCertificateSources.Uploaded:
                {
                    string path = ResolvePath(options.TlsManagedCertificate);
                    if (!File.Exists(path))
                    {
                        throw new IOException("The uploaded certificate file is missing from the data directory.");
                    }

                    var all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, null, flags);
                    cert = all.FirstOrDefault(c => c.HasPrivateKey) ?? all.FirstOrDefault();
                    return all;
                }
                case TlsCertificateSources.Store:
                {
                    using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
                    store.Open(OpenFlags.ReadOnly);
                    var found = store.Certificates.Find(X509FindType.FindByThumbprint, options.TlsCertificateStoreThumbprint, false);
                    if (found.Count == 0)
                    {
                        throw new InvalidOperationException($"No certificate with thumbprint {options.TlsCertificateStoreThumbprint} in LocalMachine\\My.");
                    }

                    cert = found[0];
                    return found;
                }
                case TlsCertificateSources.File:
                {
                    string path = Path.GetFullPath(options.TlsCertificate);
                    X509Certificate2Collection all;
                    if (X509Certificate2.GetCertContentType(path) == X509ContentType.Pkcs12)
                    {
                        string password = string.IsNullOrEmpty(options.TlsCertificatePassword) ? null : options.TlsCertificatePassword;
                        all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, flags);
                    }
                    else
                    {
                        all = new X509Certificate2Collection { X509CertificateLoader.LoadCertificateFromFile(path) };
                    }

                    cert = all.FirstOrDefault(c => c.HasPrivateKey) ?? all.FirstOrDefault();
                    return all;
                }
                default:
                {
                    string path = Path.Combine(DataDir ?? System.IO.Directory.GetCurrentDirectory(), "selfsigned-certificate.pfx");
                    if (!File.Exists(path))
                    {
                        return new X509Certificate2Collection();
                    }

                    var all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, "", flags);
                    cert = all.FirstOrDefault();
                    return all;
                }
            }
        }

        private bool SettingIsSet()
        {
            string path = hostingEnvironmentHelper.GetEditableSettingsFilePath();
            if (!File.Exists(path))
            {
                return false;
            }

            var file = JsonSerializer.Deserialize(File.ReadAllText(path), SettingsFileSerializationContext.Default.SettingsFile);
            return !string.IsNullOrEmpty(file?.ServerOptions?.TlsManagedCertificate);
        }

        /// <summary>Zmienia wyłącznie <c>ServerOptions:TlsManagedCertificate</c> w appsettings.json katalogu danych.</summary>
        private void WriteSetting(string value) => MutateSettings(file => file.TlsManagedCertificate = value);

        private void MutateSettings(Action<ServerOptionsSource> change)
        {
            string path = hostingEnvironmentHelper.GetEditableSettingsFilePath();
            lock (SettingsLock)
            {
                SettingsFile file = File.Exists(path)
                    ? JsonSerializer.Deserialize(File.ReadAllText(path), SettingsFileSerializationContext.Default.SettingsFile) ?? new SettingsFile()
                    : new SettingsFile();
                file.ServerOptions ??= new ServerOptionsSource();
                change(file.ServerOptions);

                string dir = Path.GetDirectoryName(path);
                if (!System.IO.Directory.Exists(dir))
                {
                    System.IO.Directory.CreateDirectory(dir);
                }

                File.WriteAllText(path, JsonSerializer.Serialize(file, SettingsFileSerializationContext.Default.SettingsFile));
            }
        }

        private static void DeleteOtherUploads(string tlsDir, string keepFileName)
        {
            if (!System.IO.Directory.Exists(tlsDir))
            {
                return;
            }

            foreach (string file in System.IO.Directory.EnumerateFiles(tlsDir, FilePrefix + "*.pfx"))
            {
                if (keepFileName == null || !string.Equals(Path.GetFileName(file), keepFileName, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch (IOException)
                    {
                        // Plik zajęty: zostanie usunięty przy następnej zmianie.
                    }
                }
            }
        }

        private static void CreatePrivateDirectory(string dir)
        {
            if (OperatingSystem.IsWindows())
            {
                // Na Windows dziedziczy ACL katalogu danych (konto usługi, SYSTEM, Administratorzy; ADR-032/ADR-036).
                System.IO.Directory.CreateDirectory(dir);
            }
            else
            {
                System.IO.Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        private static void WritePrivateFile(string path, byte[] bytes)
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using var stream = new FileStream(path, options);
            stream.Write(bytes);
        }
    }
}
