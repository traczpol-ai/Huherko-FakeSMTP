using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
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
                throw new ArgumentException("Ścieżka pliku tokenu jest wymagana.", nameof(filePath));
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
                WriteRestrictedFile(FilePath, token + Environment.NewLine);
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

        private static void WriteRestrictedFile(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] data = Encoding.UTF8.GetBytes(content);

            if (OperatingSystem.IsWindows())
            {
                var security = new FileSecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                foreach (var sid in new[]
                         {
                             WindowsIdentity.GetCurrent().User,
                             new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                             new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                         })
                {
                    security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
                }

                using FileStream fs = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl,
                    FileShare.None, 4096, FileOptions.None, security);
                fs.Write(data);
            }
            else
            {
                using var fs = new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                });
                fs.Write(data);
            }
        }
    }
}
