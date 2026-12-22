using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>
    /// Sprawdzenie pliku PFX z certyfikatem TLS przed jakąkolwiek zmianą w systemie (kreator i cicha instalacja):
    /// plik istnieje, otwiera się podanym hasłem, ma klucz prywatny, jest ważny teraz i nadaje się do uwierzytelniania
    /// serwera. Te same reguły co Test-FakeSmtpPfxCertificate w FakeSmtpDeployment.psm1 (skrypt sprawdza plik jeszcze
    /// raz, już jako SYSTEM). Klucz trafia tylko do pamięci (EphemeralKeySet), nic nie jest importowane.
    /// Komunikaty nigdy nie zawierają hasła. Kompiluje się dla net472 (akcja MSI) i net11.0 (testy).
    /// </summary>
    public static class PfxCertificateCheck
    {
        public const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

        public sealed class Info
        {
            public string Thumbprint { get; set; }

            public string Subject { get; set; }

            public DateTime NotAfter { get; set; }

            public bool ExpiresSoon { get; set; }
        }

        public static List<InstallerError> Validate(string path, string password, DateTime nowUtc, out Info info)
        {
            info = null;
            var errors = new List<InstallerError>();
            if (string.IsNullOrEmpty(path)) return errors;

            InstallerError Error(string detail) => new InstallerError(InstallerErrors.InvalidTlsCertificate, "TLS_PFX_FILE: " + detail);

            if (!File.Exists(path))
            {
                errors.Add(Error($"file '{path}' does not exist or cannot be accessed. Give a local path (the SYSTEM account must be able to read the file)."));
                return errors;
            }

            X509Certificate2 cert;
            try
            {
#pragma warning disable SYSLIB0057 // net472 nie ma X509CertificateLoader; ten sam konstruktor działa w obu.
                cert = new X509Certificate2(path, password ?? string.Empty, X509KeyStorageFlags.EphemeralKeySet);
#pragma warning restore SYSLIB0057
            }
            catch (CryptographicException)
            {
                errors.Add(Error($"cannot open file '{path}': wrong password (TLS_PFX_PASSWORD) or the file is not in the PFX (PKCS#12) format."));
                return errors;
            }

            using (cert)
            {
                string name = $"certificate '{cert.Subject}'";
                if (!cert.HasPrivateKey) errors.Add(Error($"{name} has no private key. Export it together with the private key."));
                if (cert.NotAfter.ToUniversalTime() < nowUtc) errors.Add(Error($"{name} expired on {cert.NotAfter:yyyy-MM-dd}."));
                if (cert.NotBefore.ToUniversalTime() > nowUtc) errors.Add(Error($"{name} is not valid until {cert.NotBefore:yyyy-MM-dd}."));

                var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
                if (eku != null && !eku.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == ServerAuthenticationOid))
                {
                    errors.Add(Error($"{name} is not meant for server authentication (no Server Authentication extension {ServerAuthenticationOid})."));
                }

                info = new Info
                {
                    Thumbprint = cert.Thumbprint,
                    Subject = cert.Subject,
                    NotAfter = cert.NotAfter,
                    ExpiresSoon = cert.NotAfter.ToUniversalTime() < nowUtc.AddDays(30),
                };
            }

            return errors;
        }
    }
}
