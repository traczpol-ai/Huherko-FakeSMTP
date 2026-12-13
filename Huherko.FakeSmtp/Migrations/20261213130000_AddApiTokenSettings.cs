using System;
using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-077: ustawienia tokenów API (długość, ważność) i wskazówka (3 + 3 znaki) przy tokenie.</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261213130000_AddApiTokenSettings")]
public partial class AddApiTokenSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Hint",
            table: "ApiTokens",
            type: "TEXT",
            maxLength: 16,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ApiTokenSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false),
                TokenLength = table.Column<int>(type: "INTEGER", nullable: false),
                DefaultExpiryDays = table.Column<int>(type: "INTEGER", nullable: false),
                MaxExpiryDays = table.Column<int>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApiTokenSettings", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ApiTokenSettings");
        // SQLite przez EF nie obsługuje DropColumn; kolumna nie ma indeksu, więc wystarcza ALTER TABLE ... DROP COLUMN (SQLite 3.35+).
        migrationBuilder.Sql("ALTER TABLE \"ApiTokens\" DROP COLUMN \"Hint\";");
    }
}
