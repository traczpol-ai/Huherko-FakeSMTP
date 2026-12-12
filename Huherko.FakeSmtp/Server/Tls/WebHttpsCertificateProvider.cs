using System;
using System.Security.Cryptography.X509Certificates;
using Huherko.FakeSmtp.Server.Settings;
using Microsoft.Extensions.Options;
using Serilog;

namespace Huherko.FakeSmtp.Server.Tls
{
    /// <summary>
    /// ADR-052: certyfikat HTTPS panelu WWW. Gdy <c>ServerOptions:WebHttps</c> = true, adresy <c>https://</c> z
    /// <c>Urls</c> używają tego samego certyfikatu co SMTP/IMAP/POP3 (wgrany w panelu, z magazynu, z pliku albo
    /// samopodpisany). Certyfikat jest wybierany przy każdym nowym połączeniu TLS, więc jego zmiana w panelu działa
    /// na panel od razu, bez restartu; zmiana samych adresów (<c>Urls</c>) wymaga restartu usługi.
    /// </summary>
    public class WebHttpsCertificateProvider
    {
        private readonly IOptionsMonitor<ServerOptions> options;
        private readonly object sync = new();
        private string cachedKey;
        private X509Certificate2 cached;

        public WebHttpsCertificateProvider(IOptionsMonitor<ServerOptions> options)
        {
            this.options = options;
        }

        public bool Enabled => options.CurrentValue.WebHttps;

        /// <summary>Certyfikat dla nowego połączenia HTTPS (null, gdy WebHttps wyłączone albo certyfikatu nie da się wczytać).</summary>
        public X509Certificate2 GetCertificate()
        {
            ServerOptions o = options.CurrentValue;
            if (!o.WebHttps)
            {
                return null;
            }

            string key = string.Join('|', o.TlsManagedCertificate, o.TlsCertificateStoreThumbprint, o.TlsCertificate,
                o.TlsCertificatePrivateKey, o.HostName);
            lock (sync)
            {
                if (cached != null && key == cachedKey)
                {
                    return cached;
                }

                try
                {
                    // Certyfikat jest potrzebny panelowi także przy TlsMode=None (wtedy SMTP nie używa TLS).
                    ServerOptions forWeb = o.TlsMode == TlsMode.None && o.Pop3TlsMode == TlsMode.None && o.ImapTlsMode == TlsMode.None
                        ? o with { TlsMode = TlsMode.StartTls }
                        : o;
                    X509Certificate2 cert = CertificateHelper.GetTlsCertificate(forWeb, Log.Logger);
                    if (cert != null)
                    {
                        cached = cert;
                        cachedKey = key;
                    }

                    return cert;
                }
                catch (Exception e)
                {
                    Log.Logger.Error(e, "The web panel HTTPS certificate could not be loaded");
                    return cached;
                }
            }
        }
    }
}
