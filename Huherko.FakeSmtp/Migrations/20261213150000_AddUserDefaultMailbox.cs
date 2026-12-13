using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-079: domyślna skrzynka konta (zastępuje pole DefaultMailbox starej listy ServerOptions.Users).</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261213150000_AddUserDefaultMailbox")]
public partial class AddUserDefaultMailbox : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DefaultMailbox",
            table: "AppUsers",
            type: "TEXT",
            maxLength: 256,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // SQLite przez EF nie obsługuje DropColumn; kolumna nie ma indeksu (SQLite 3.35+).
        migrationBuilder.Sql("ALTER TABLE \"AppUsers\" DROP COLUMN \"DefaultMailbox\";");
    }
}
