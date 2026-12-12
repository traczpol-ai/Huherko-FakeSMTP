using System;
using System.IO;
using Microsoft.Extensions.Logging;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>
    /// Katalog plików eksportu (ADR-064). Pliki mają nazwy z identyfikatora zadania, nie z danych użytkownika, i są wydawane
    /// wyłącznie przez API po sprawdzeniu właściciela zadania. Na systemach uniksowych katalog i pliki są prywatne (0700/0600).
    /// </summary>
    public sealed class ExportFileStore
    {
        private readonly ILogger logger;

        public ExportFileStore(string root, ILogger logger = null)
        {
            Root = Path.GetFullPath(root);
            this.logger = logger;
        }

        public string Root { get; }

        public void EnsureDirectory()
        {
            if (!Directory.Exists(Root))
            {
                Directory.CreateDirectory(Root);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        public static string StoredName(Guid jobId) => jobId.ToString("N") + ".bin";

        public string PathOf(string storedName)
        {
            if (string.IsNullOrEmpty(storedName) || storedName.IndexOfAny(new[] { '/', '\\' }) >= 0 || storedName.Contains(".."))
            {
                throw new ArgumentException("Invalid stored file name.", nameof(storedName));
            }

            return Path.Combine(Root, storedName);
        }

        public string PartPath(Guid jobId) => PathOf(StoredName(jobId) + ".part");

        public FileStream CreatePart(Guid jobId)
        {
            EnsureDirectory();
            string path = PartPath(jobId);
            var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 64 * 1024);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return stream;
        }

        public string TempPath(Guid jobId, int part) => PathOf(StoredName(jobId) + ".pst" + part.ToString(System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>A private working file for formats that need random access (PST); the caller deletes it.</summary>
        public FileStream CreateTemp(Guid jobId, int part)
        {
            EnsureDirectory();
            string path = TempPath(jobId, part);
            var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 64 * 1024);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return stream;
        }

        public void Commit(Guid jobId) => File.Move(PartPath(jobId), PathOf(StoredName(jobId)), overwrite: true);

        public void DiscardPart(Guid jobId) => TryDelete(PartPath(jobId));

        public void DeleteTemp(Guid jobId, int part) => TryDelete(TempPath(jobId, part));

        public void Delete(string storedName)
        {
            if (!string.IsNullOrEmpty(storedName))
            {
                TryDelete(PathOf(storedName));
            }
        }

        public bool Exists(string storedName) => !string.IsNullOrEmpty(storedName) && File.Exists(PathOf(storedName));

        public FileStream OpenRead(string storedName) => new FileStream(PathOf(storedName), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);

        /// <summary>Nazwy wszystkich plików w katalogu (do usuwania osieroconych).</summary>
        public string[] ListNames()
        {
            if (!Directory.Exists(Root))
            {
                return Array.Empty<string>();
            }

            string[] files = Directory.GetFiles(Root);
            for (int i = 0; i < files.Length; i++)
            {
                files[i] = Path.GetFileName(files[i]);
            }

            return files;
        }

        private void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException e)
            {
                logger?.LogWarning("Could not delete export file ({Error})", e.GetType().Name);
            }
            catch (UnauthorizedAccessException e)
            {
                logger?.LogWarning("Could not delete export file ({Error})", e.GetType().Name);
            }
        }
    }
}
