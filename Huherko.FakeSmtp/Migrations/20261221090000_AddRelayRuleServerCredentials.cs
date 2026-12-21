using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-090: each relay rule carries its own server login, password and sender address.</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261221090000_AddRelayRuleServerCredentials")]
public partial class AddRelayRuleServerCredentials : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "TargetLogin", table: "RelayRules", type: "TEXT", maxLength: 256, nullable: true);
        migrationBuilder.AddColumn<string>(name: "TargetPassword", table: "RelayRules", type: "TEXT", maxLength: 256, nullable: true);
        migrationBuilder.AddColumn<string>(name: "SenderAddress", table: "RelayRules", type: "TEXT", maxLength: 320, nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // SQLite przez EF nie obsługuje DropColumn; kolumny nie mają indeksów (SQLite 3.35+).
        migrationBuilder.Sql("ALTER TABLE \"RelayRules\" DROP COLUMN \"TargetLogin\";");
        migrationBuilder.Sql("ALTER TABLE \"RelayRules\" DROP COLUMN \"TargetPassword\";");
        migrationBuilder.Sql("ALTER TABLE \"RelayRules\" DROP COLUMN \"SenderAddress\";");
    }
}
