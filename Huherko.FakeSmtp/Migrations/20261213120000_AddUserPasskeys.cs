using System;
using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-076: passkeys (WebAuthn) jako drugi składnik logowania kont lokalnych oraz flaga wymagania na koncie.</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261213120000_AddUserPasskeys")]
public partial class AddUserPasskeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "PasskeyRequired",
            table: "AppUsers",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "UserPasskeys",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                CredentialId = table.Column<byte[]>(type: "BLOB", maxLength: 1024, nullable: false),
                PublicKey = table.Column<byte[]>(type: "BLOB", maxLength: 2048, nullable: false),
                SignCount = table.Column<long>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                AaGuid = table.Column<Guid>(type: "TEXT", nullable: false),
                Transports = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                IsBackupEligible = table.Column<bool>(type: "INTEGER", nullable: false),
                IsBackedUp = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                LastUsedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserPasskeys", x => x.Id);
                table.ForeignKey(
                    name: "FK_UserPasskeys_AppUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AppUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_UserPasskeys_CredentialId", table: "UserPasskeys", column: "CredentialId", unique: true);
        migrationBuilder.CreateIndex(name: "IX_UserPasskeys_UserId", table: "UserPasskeys", column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "UserPasskeys");
        // Migracja bez modelu docelowego (Designer): EF nie umie przebudować tabeli w SQLite, więc kolumnę usuwa SQL (SQLite 3.35+).
        migrationBuilder.Sql("ALTER TABLE \"AppUsers\" DROP COLUMN \"PasskeyRequired\";");
    }
}
