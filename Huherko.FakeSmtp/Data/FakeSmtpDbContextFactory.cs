using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>
    /// Design-time factory for creating FakeSmtpDbContext instances.
    /// This allows EF Core tools to create the context without running the application.
    /// </summary>
    public class FakeSmtpDbContextFactory : IDesignTimeDbContextFactory<FakeSmtpDbContext>
    {
        public FakeSmtpDbContext CreateDbContext(string[] args)
        {
            var optionsBuilder = new DbContextOptionsBuilder<FakeSmtpDbContext>();
            
            // Use SQLite for design-time operations
            optionsBuilder.UseSqlite("Data Source=fakesmtp.db");
            
            return new FakeSmtpDbContext(optionsBuilder.Options);
        }
    }
}
