using System;
using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-078: globalne wymaganie passkey dla kont lokalnych.</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261213140000_AddPasskeySettings")]
public partial class AddPasskeySettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PasskeySettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false),
                RequireForAllLocalUsers = table.Column<bool>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PasskeySettings", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "PasskeySettings");
    }
}
