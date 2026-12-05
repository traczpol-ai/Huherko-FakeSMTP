using System;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Huherko.FakeSmtp.Data;

namespace Huherko.FakeSmtp.Tests.DBMigrations.Helpers
{
    public class SqliteInMemory : IDisposable
    {
        private readonly DbConnection _connection;

        public SqliteInMemory()
        {
            this.ContextOptions = new DbContextOptionsBuilder<FakeSmtpDbContext>()
                .UseSqlite($"Data Source=file:cachedb{Guid.NewGuid()}?mode=memory&cache=shared")
                .Options;
            _connection = RelationalOptionsExtension.Extract(ContextOptions).Connection;
            using var context = new FakeSmtpDbContext(ContextOptions);
            context.Database.Migrate();
        }

        protected internal DbContextOptions<FakeSmtpDbContext> ContextOptions { get; }

  

        public void Dispose() => _connection?.Dispose();
    }
}