using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>File with the generated one-time password of the first administrator (ADR-097).</summary>
    public interface IInitialAdminPasswordFile
    {
        /// <summary>Path of the file. It may be shown and logged; the password itself never is.</summary>
        string FilePath { get; }

        /// <summary>Saves the password, replacing an older file, readable only for the account of the process.</summary>
        void Write(string password);

        void Delete();

        /// <summary>
        /// Deletes the file as soon as the password in it opens no account any more (changed at the first sign-in, reset or
        /// recovered). Returns true when the file is still needed.
        /// </summary>
        Task<bool> DeleteIfUsedAsync(FakeSmtpDbContext dbContext, CancellationToken cancellationToken = default);
    }

    public class InitialAdminPasswordFile : IInitialAdminPasswordFile
    {
        public const string DefaultFileName = "initial-admin-password.txt";
        public const int GeneratedLength = 24;

        // No characters that are easily confused when the password is typed by hand (0/O, 1/l/I).
        private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

        private readonly IAppPasswordHasher passwordHasher;

        public InitialAdminPasswordFile(string filePath, IAppPasswordHasher passwordHasher)
        {
            ArgumentException.ThrowIfNullOrEmpty(filePath);
            FilePath = Path.GetFullPath(filePath);
            this.passwordHasher = passwordHasher;
        }

        public string FilePath { get; }

        /// <summary>A random password (about 139 bits) that meets the password policy.</summary>
        public static string GeneratePassword(IPasswordPolicy policy, string login)
        {
            while (true)
            {
                string password = RandomNumberGenerator.GetString(Alphabet, GeneratedLength);
                if (policy.Validate(password, login).Count == 0)
                {
                    return password;
                }
            }
        }

        public void Write(string password)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); // File.Delete fails when the directory is missing
            File.Delete(FilePath);
            RestrictedFile.WriteNew(FilePath, password + Environment.NewLine);
        }

        public void Delete()
        {
            try
            {
                File.Delete(FilePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Tried again after the next password change and at the next start.
            }
        }

        public async Task<bool> DeleteIfUsedAsync(FakeSmtpDbContext dbContext, CancellationToken cancellationToken = default)
        {
            string password;
            try
            {
                if (!File.Exists(FilePath))
                {
                    return false;
                }

                password = (await File.ReadAllTextAsync(FilePath, cancellationToken)).Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return File.Exists(FilePath);
            }

            var waiting = await dbContext.AppUsers.AsNoTracking()
                .Where(u => u.RoleId == Role.AdministratorId && u.MustChangePassword)
                .ToListAsync(cancellationToken);
            if (password.Length > 0 && waiting.Any(u => passwordHasher.VerifyPassword(u, password) != PasswordCheckResult.Failed))
            {
                return true;
            }

            Delete();
            return false;
        }
    }
}
