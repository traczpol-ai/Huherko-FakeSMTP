using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-091: size of the Bcc headers in a message (null = not counted yet, filled at startup) and English role descriptions.</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261222190000_AddHiddenHeaderLength")]
public partial class AddHiddenHeaderLength : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "HiddenHeaderLength", table: "Messages", type: "INTEGER", nullable: true);
        migrationBuilder.Sql("UPDATE \"Roles\" SET \"Description\" = 'Full access to all messages and the configuration' WHERE \"Id\" = 1;");
        migrationBuilder.Sql("UPDATE \"Roles\" SET \"Description\" = 'Access only to messages within the scope of the ACL rules' WHERE \"Id\" = 2;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("UPDATE \"Roles\" SET \"Description\" = 'Pełny dostęp do wszystkich wiadomości i konfiguracji' WHERE \"Id\" = 1;");
        migrationBuilder.Sql("UPDATE \"Roles\" SET \"Description\" = 'Dostęp tylko do wiadomości w zakresie reguł ACL' WHERE \"Id\" = 2;");

        // SQLite through EF has no DropColumn; the column has no index (SQLite 3.35+).
        migrationBuilder.Sql("ALTER TABLE \"Messages\" DROP COLUMN \"HiddenHeaderLength\";");
    }
}
