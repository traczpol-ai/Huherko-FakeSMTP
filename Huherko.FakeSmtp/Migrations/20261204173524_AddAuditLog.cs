using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Timestamp = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ActorName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Channel = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    SourceIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    TargetType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    TargetId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    TargetName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    DetailsJson = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_Action_Timestamp",
                table: "AuditEvents",
                columns: new[] { "Action", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_ActorUserId_Timestamp",
                table: "AuditEvents",
                columns: new[] { "ActorUserId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_Category_Timestamp",
                table: "AuditEvents",
                columns: new[] { "Category", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_TargetType_TargetId",
                table: "AuditEvents",
                columns: new[] { "TargetType", "TargetId" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_Timestamp",
                table: "AuditEvents",
                column: "Timestamp");
            // Etap 14 (ADR-033): AuditEvents jest append-only także na poziomie bazy. UPDATE jest zawsze odrzucany;
            // DELETE tylko wtedy, gdy bramka AuditPurgeGate jest otwarta, a otwiera ją wyłącznie przebieg retencji
            // audytu w tej samej transakcji (AuditRetention). Bramka nie jest częścią modelu EF.
            migrationBuilder.Sql("CREATE TABLE \"AuditPurgeGate\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_AuditPurgeGate\" PRIMARY KEY, \"IsOpen\" INTEGER NOT NULL DEFAULT 0);");
            migrationBuilder.Sql("INSERT INTO \"AuditPurgeGate\" (\"Id\", \"IsOpen\") VALUES (1, 0);");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_AuditEvents_NoUpdate\" BEFORE UPDATE ON \"AuditEvents\" " +
                "BEGIN SELECT RAISE(ABORT, 'AuditEvents is append-only'); END;");
            migrationBuilder.Sql(
                "CREATE TRIGGER \"TR_AuditEvents_NoDelete\" BEFORE DELETE ON \"AuditEvents\" " +
                "WHEN NOT EXISTS (SELECT 1 FROM \"AuditPurgeGate\" WHERE \"Id\" = 1 AND \"IsOpen\" = 1) " +
                "BEGIN SELECT RAISE(ABORT, 'AuditEvents is append-only'); END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_AuditEvents_NoDelete\";");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"TR_AuditEvents_NoUpdate\";");
            migrationBuilder.Sql("DROP TABLE IF EXISTS \"AuditPurgeGate\";");
            migrationBuilder.DropTable(
                name: "AuditEvents");
        }
    }
}
