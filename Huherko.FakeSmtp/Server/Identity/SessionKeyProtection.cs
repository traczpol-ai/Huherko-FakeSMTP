using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>The certificate set in SessionKeys:CertificatePath cannot be used. The message tells the administrator what to correct.</summary>
    public class SessionKeyCertificateException : Exception
    {
        public SessionKeyCertificateException(string path, string reason, Exception innerException = null)
            : base($"The certificate for the session keys '{path}' (SessionKeys:CertificatePath) cannot be used: {reason.TrimEnd('.')}. The program did not start. " +
                   "Correct the path or the password, or remove the setting to use a certificate that the program creates.", innerException)
        {
        }
    }

    /// <summary>
    /// ADR-098: outside Windows, ASP.NET Core writes the keys of the session cookies to the disk in readable form. Here they are encrypted
    /// with a certificate: the one of the administrator, or one that the program creates at the first start. The keys are in the data
    /// directory and the certificate is not, so a copy of the data directory is not enough to forge a session. On Windows the system
    /// (DPAPI) encrypts the keys and nothing changes.
    /// </summary>
    /// <remarks>The keys protect only sign-in cookies, form tokens and a running Entra sign-in. Whoever loses them signs in again.</remarks>
    public sealed class SessionKeyProtection
    {
        public const string Section = "SessionKeys";
        public const string KeyDirectoryName = "session-keys";
        public const string CertificateFileName = "session-keys.pfx";

        private const string ApplicationName = "HuherkoFakeSMTP";
        private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        private const UnixFileMode OwnerOnlyDirectory = OwnerOnlyFile | UnixFileMode.UserExecute;

        private readonly string dataDirectory;
        private readonly string certificatePath;
        private readonly string certificatePassword;
        private readonly string certificateDirectory;
        private readonly ILogger log;

        public SessionKeyProtection(IConfiguration configuration, string dataDirectory, ILogger log)
        {
            IConfigurationSection section = configuration.GetSection(Section);
            this.dataDirectory = Path.GetFullPath(dataDirectory);
            this.log = log;
            certificatePath = section["CertificatePath"]?.Trim();
            certificatePassword = section["CertificatePassword"];
            certificateDirectory = section["CertificateDirectory"]?.Trim();
        }

        public string KeyDirectory => Path.Join(dataDirectory, KeyDirectoryName);

        /// <summary>Only for the running server: the command line tools share the data directory, but may run under another account.</summary>
        public void AddTo(IServiceCollection services)
        {
            if (OperatingSystem.IsWindows())
            {
                if (!string.IsNullOrEmpty(certificatePath) || !string.IsNullOrEmpty(certificateDirectory))
                {
                    log.Warning("The settings of the section SessionKeys are not used on Windows, where the system encrypts the session keys");
                }

                return;
            }

            IDataProtectionBuilder builder = services.AddDataProtection().SetApplicationName(ApplicationName);
            bool ownCertificate = !string.IsNullOrEmpty(certificatePath);
            X509Certificate2 certificate = ownCertificate ? LoadOwnCertificate() : null;

            try
            {
                certificate ??= LoadOrCreateCertificate();
                Directory.CreateDirectory(KeyDirectory, OwnerOnlyDirectory);
                RemoveUnusableKeys(certificate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                // Never fall back to readable keys on the disk.
                log.Warning("The session keys cannot be stored encrypted ({reason}). They stay in memory, so everybody has to sign in again after a restart. " +
                            "Give the program a writable directory outside the data directory in SessionKeys:CertificateDirectory", ex.Message);
                builder.UseEphemeralDataProtectionProvider();
                return;
            }

            string usedPath = ownCertificate ? Path.GetFullPath(certificatePath) : CertificateFile;
            if (IsInside(usedPath, dataDirectory))
            {
                log.Warning("The certificate for the session keys '{path}' is inside the data directory, so a copy of the directory contains the key as well. " +
                            "Move it to another directory", usedPath);
            }

            builder.PersistKeysToFileSystem(new DirectoryInfo(KeyDirectory)).ProtectKeysWithCertificate(certificate);
            log.Information("Session keys are encrypted with the certificate {path}, thumbprint {thumbprint}", usedPath, certificate.Thumbprint);
        }

        private string CertificateFile => Path.Join(Path.GetFullPath(string.IsNullOrEmpty(certificateDirectory) ? DefaultCertificateDirectory() : certificateDirectory),
            CertificateFileName);

        private static string DefaultCertificateDirectory()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            return string.IsNullOrEmpty(root) ? throw new IOException("The account of the program has no home directory") : Path.Join(root, "HuherkoFakeSMTP-keys");
        }

        private X509Certificate2 LoadOwnCertificate()
        {
            X509Certificate2 certificate;
            try
            {
                certificate = CertificateHelper.LoadCertificate(certificatePath, certificatePassword);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                throw new SessionKeyCertificateException(certificatePath, ex.Message, ex);
            }

            return HasRsaKey(certificate)
                ? certificate
                : throw new SessionKeyCertificateException(certificatePath, "a PFX file with an RSA private key is needed");
        }

        [UnsupportedOSPlatform("windows")]
        private X509Certificate2 LoadOrCreateCertificate()
        {
            string path = CertificateFile;
            if (!File.Exists(path))
            {
                CreateCertificate(path);
            }

            X509Certificate2 certificate;
            try
            {
                certificate = CertificateHelper.LoadCertificate(path, null);
            }
            catch (CryptographicException ex)
            {
                throw new CryptographicException($"The file '{path}' is damaged; delete it and the program creates a new one", ex);
            }

            return HasRsaKey(certificate) ? certificate : throw new CryptographicException($"The file '{path}' has no RSA private key");
        }

        [UnsupportedOSPlatform("windows")]
        private void CreateCertificate(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path), OwnerOnlyDirectory);

            using RSA key = RSA.Create(3072);
            var request = new CertificateRequest("CN=Huherko FakeSMTP session keys", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            // The certificate only carries the key. Nobody checks its dates, and it must not look expired one day.
            using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(50));

            // A complete file appears under the final name, and of two programs that start together the first one wins.
            string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var file = new FileStream(temporary, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = OwnerOnlyFile }))
                {
                    file.Write(certificate.Export(X509ContentType.Pkcs12));
                    file.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: false);
                log.Information("Created a certificate for the session keys: {path}", path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another program has just created it.
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        /// <summary>
        /// Deletes keys that are readable or belong to another certificate. A readable key may have been copied already, and the program
        /// would otherwise go on using it for up to 90 days.
        /// </summary>
        private void RemoveUnusableKeys(X509Certificate2 certificate)
        {
            string[] unusable = Directory.GetFiles(KeyDirectory, "key-*.xml").Where(f => !IsEncryptedFor(f, certificate)).ToArray();
            foreach (string file in unusable)
            {
                File.Delete(file);
            }

            if (unusable.Length > 0)
            {
                log.Information("Removed {count} session keys that were not encrypted with the present certificate. Everybody has to sign in again", unusable.Length);
            }
        }

        private static bool IsEncryptedFor(string file, X509Certificate2 certificate)
        {
            try
            {
                XDocument document = XDocument.Load(file);
                return document.Descendants().All(e => e.Name.LocalName != "masterKey")
                       && document.Descendants().Any(e => e.Name.LocalName == "X509Certificate"
                                                          && Convert.FromBase64String(e.Value).AsSpan().SequenceEqual(certificate.RawData));
            }
            catch (Exception ex) when (ex is XmlException or FormatException)
            {
                return false;
            }
        }

        private static bool HasRsaKey(X509Certificate2 certificate)
        {
            using RSA key = certificate.HasPrivateKey ? certificate.GetRSAPrivateKey() : null;
            return key != null;
        }

        private static bool IsInside(string path, string directory)
        {
            string relative = Path.GetRelativePath(directory, path);
            return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal);
        }
    }
}
