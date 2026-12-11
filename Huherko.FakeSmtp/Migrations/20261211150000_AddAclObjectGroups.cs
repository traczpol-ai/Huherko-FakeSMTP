using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <inheritdoc />
public partial class AddAclObjectGroups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AclObjectGroups",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AclObjectGroups", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "AclObjectEntries",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                GroupId = table.Column<long>(type: "INTEGER", nullable: false),
                Value = table.Column<string>(type: "TEXT", maxLength: 320, nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AclObjectEntries", x => x.Id);
                table.ForeignKey(
                    name: "FK_AclObjectEntries_AclObjectGroups_GroupId",
                    column: x => x.GroupId,
                    principalTable: "AclObjectGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AclObjectEntries_GroupId_Value",
            table: "AclObjectEntries",
            columns: new[] { "GroupId", "Value" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AclObjectGroups_NormalizedName",
            table: "AclObjectGroups",
            column: "NormalizedName",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AclObjectEntries");
        migrationBuilder.DropTable(name: "AclObjectGroups");
    }
}
