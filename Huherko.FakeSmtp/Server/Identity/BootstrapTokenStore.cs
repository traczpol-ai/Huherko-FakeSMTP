using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>Jednorazowy token zdalnego bootstrapu administratora (ADR-004 pkt 2).</summary>
    public interface IBootstrapTokenStore
    {
        /// <summary>Ścieżka pliku z tokenem (do pokazania administratorowi, nigdy sam token).</summary>
        string FilePath { get; }

        bool IsActive { get; }

        /// <summary>Generuje nowy token, zapisuje go do <see cref="FilePath"/> z ograniczonymi uprawnieniami i zwraca go.</summary>
        string Generate();

        /// <summary>Sprawdza token w czasie stałym. Nie zużywa go.</summary>
        bool Validate(string token);

        /// <summary>Unieważnia token na stałe (do restartu procesu) i kasuje plik.</summary>
        void Invalidate();
    }

    /// <summary>
    /// Token: 32 bajty z CSPRNG, base64url. W pamięci trzymany jest tylko skrót SHA-256,
    /// token istnieje jawnie wyłącznie w pliku, który może odczytać właściciel procesu
    /// (Unix: 0600; Windows: ACL bez dziedziczenia dla bieżącego konta, SYSTEM i Administrators).
    /// Token nie trafia do logów.
    /// </summary>
    public class BootstrapTokenStore : IBootstrapTokenStore
    {
        public const string DefaultFileName = "bootstrap-token.txt";

        private readonly object sync = new();
        private byte[] tokenHash;

        public BootstrapTokenStore(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
            {
                throw new ArgumentException("The token file path is required.", nameof(filePath));
            }

            FilePath = Path.GetFullPath(filePath);
        }

        public string FilePath { get; }

        public bool IsActive
        {
            get
            {
                lock (sync)
                {
                    return tokenHash != null;
                }
            }
        }

        public string Generate()
        {
            string token = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

            lock (sync)
            {
                DeleteFileQuietly();
                RestrictedFile.WriteNew(FilePath, token + Environment.NewLine);
                tokenHash = Hash(token);
            }

            return token;
        }

        public bool Validate(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            byte[] candidate = Hash(token.Trim());
            lock (sync)
            {
                return tokenHash != null && CryptographicOperations.FixedTimeEquals(candidate, tokenHash);
            }
        }

        public void Invalidate()
        {
            lock (sync)
            {
                tokenHash = null;
                DeleteFileQuietly();
            }
        }

        private void DeleteFileQuietly()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                }
            }
            catch (IOException)
            {
                // Plik zostanie nadpisany przy następnym Generate; brak skrótu w pamięci i tak go unieważnia.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

        private static string Base64UrlEncode(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
