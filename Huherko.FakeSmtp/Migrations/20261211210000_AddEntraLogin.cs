using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <inheritdoc />
public partial class AddEntraLogin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "EntraSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false),
                IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                TenantId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                ClientId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Scopes = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                RedirectUri = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                LocalLoginEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EntraSettings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "UserExternalIdentities",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                TenantId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                ObjectId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                ExpectedUpn = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                LinkedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                LastLoginAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserExternalIdentities", x => x.Id);
                table.ForeignKey(
                    name: "FK_UserExternalIdentities_AppUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AppUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_UserExternalIdentities_TenantId_ObjectId", table: "UserExternalIdentities", columns: new[] { "TenantId", "ObjectId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_UserExternalIdentities_UserId", table: "UserExternalIdentities", column: "UserId", unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "UserExternalIdentities");
        migrationBuilder.DropTable(name: "EntraSettings");
    }
}
