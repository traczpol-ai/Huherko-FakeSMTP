using System;
using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-072: wielu dzierżawców Entra ID. Dotychczasowa konfiguracja jednego dzierżawcy jest kopiowana jako „Default”.</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261212230000_AddEntraTenants")]
public partial class AddEntraTenants : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "EntraTenants",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                TenantId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                ClientId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Scopes = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                RedirectUri = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EntraTenants", x => x.Id);
            });

        migrationBuilder.CreateIndex(name: "IX_EntraTenants_TenantId", table: "EntraTenants", column: "TenantId", unique: true);

        // Zgodność wsteczna: jedyny dotychczasowy dzierżawca staje się pierwszym wpisem. Dawna flaga IsEnabled działała
        // tylko przy wypełnionym Tenant ID i Client ID; powiązania kont (UserExternalIdentities) już wskazują ten TenantId.
        migrationBuilder.Sql(@"
INSERT INTO EntraTenants (Id, Name, TenantId, ClientId, Scopes, RedirectUri, IsEnabled, CreatedAt, UpdatedAt)
SELECT hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)),
       'Default', lower(TenantId), lower(COALESCE(ClientId, '')), Scopes, RedirectUri,
       CASE WHEN IsEnabled <> 0 AND COALESCE(ClientId, '') <> '' THEN 1 ELSE 0 END, UpdatedAt, UpdatedAt
FROM EntraSettings
WHERE TenantId IS NOT NULL AND TRIM(TenantId) <> '';");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "EntraTenants");
    }
}
