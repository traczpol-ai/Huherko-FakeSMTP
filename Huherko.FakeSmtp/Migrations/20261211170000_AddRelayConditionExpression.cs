using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-057: wyrażenie warunków polityki relay (AND/OR/nawiasy). Kolumna opcjonalna: dotychczasowe reguły działają bez zmian.</summary>
public partial class AddRelayConditionExpression : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ConditionExpression",
            table: "RelayRules",
            type: "TEXT",
            maxLength: 4000,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ConditionExpression",
            table: "RelayRules");
    }
}
