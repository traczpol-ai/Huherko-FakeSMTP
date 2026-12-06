using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <inheritdoc />
public partial class AddRelayRules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RelayRules",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                Action = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Scope = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                RedirectTo = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                TargetHost = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                TargetPort = table.Column<int>(type: "INTEGER", nullable: true),
                TargetTlsMode = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RelayRules", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "RelayRuleConditions",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                RuleId = table.Column<long>(type: "INTEGER", nullable: false),
                Type = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                Value = table.Column<string>(type: "TEXT", maxLength: 998, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RelayRuleConditions", x => x.Id);
                table.ForeignKey(
                    name: "FK_RelayRuleConditions_RelayRules_RuleId",
                    column: x => x.RuleId,
                    principalTable: "RelayRules",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RelayRuleConditions_RuleId",
            table: "RelayRuleConditions",
            column: "RuleId");

        migrationBuilder.CreateIndex(
            name: "IX_RelayRules_SortOrder",
            table: "RelayRules",
            column: "SortOrder");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RelayRuleConditions");

        migrationBuilder.DropTable(
            name: "RelayRules");
    }
}
