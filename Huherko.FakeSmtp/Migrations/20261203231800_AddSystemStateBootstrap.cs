using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations
{
    /// <inheritdoc />
    public partial class AddSystemStateBootstrap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SystemState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    BootstrapCompleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    BootstrapCompletedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    BootstrapCompletedVia = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemState", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "SystemState",
                columns: new[] { "Id", "BootstrapCompleted", "BootstrapCompletedAt", "BootstrapCompletedVia" },
                values: new object[] { 1, false, null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SystemState");
        }
    }
}
