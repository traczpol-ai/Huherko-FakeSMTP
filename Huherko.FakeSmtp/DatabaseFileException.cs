using System;
using Microsoft.Data.Sqlite;

namespace Huherko.FakeSmtp
{
    /// <summary>The database file cannot be used. The message tells the administrator which file it is and what to do.</summary>
    public class DatabaseFileException : Exception
    {
        private const int SqliteCorrupt = 11;
        private const int SqliteNotADatabase = 26;

        public DatabaseFileException(string database, SqliteException innerException)
            : base($"The database file '{database}' is damaged or is not a database ({innerException.Message.TrimEnd('.')}). The program did not start. " +
                   "Restore the file from a backup, or move it away to start with an empty database.", innerException)
        {
        }

        public static bool IsDamage(SqliteException exception) => exception.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase;
    }
}
