using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <inheritdoc />
public partial class AddExportJobs : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Istniejące konta zachowują dotychczasowe pobieranie EML i MSG (flagi 1 + 2).
        migrationBuilder.AddColumn<int>(name: "ExportFormats", table: "AppUsers", type: "INTEGER", nullable: false, defaultValue: 3);
        migrationBuilder.AddColumn<int>(name: "ExportFormats", table: "UserGroups", type: "INTEGER", nullable: false, defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "ExportJobs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                ScopeUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                Format = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Status = table.Column<int>(type: "INTEGER", nullable: false),
                RequestJson = table.Column<string>(type: "TEXT", nullable: false),
                TotalCount = table.Column<int>(type: "INTEGER", nullable: false),
                ProcessedCount = table.Column<int>(type: "INTEGER", nullable: false),
                ErrorCount = table.Column<int>(type: "INTEGER", nullable: false),
                MessagesJson = table.Column<string>(type: "TEXT", nullable: true),
                StoredFile = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                FileName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                ContentType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                FileSize = table.Column<long>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                StartedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                FinishedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                ExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ExportJobs", x => x.Id);
                table.ForeignKey(
                    name: "FK_ExportJobs_AppUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AppUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ExportTemplates",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                UserId = table.Column<Guid>(type: "TEXT", nullable: true),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Format = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                SettingsJson = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ExportTemplates", x => x.Id);
                table.ForeignKey(
                    name: "FK_ExportTemplates_AppUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AppUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_ExportJobs_UserId_CreatedAt", table: "ExportJobs", columns: new[] { "UserId", "CreatedAt" });
        migrationBuilder.CreateIndex(name: "IX_ExportJobs_Status", table: "ExportJobs", column: "Status");
        migrationBuilder.CreateIndex(name: "IX_ExportTemplates_UserId", table: "ExportTemplates", column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ExportTemplates");
        migrationBuilder.DropTable(name: "ExportJobs");
        migrationBuilder.DropColumn(name: "ExportFormats", table: "UserGroups");
        migrationBuilder.DropColumn(name: "ExportFormats", table: "AppUsers");
    }
}
