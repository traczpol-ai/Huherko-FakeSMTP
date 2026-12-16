using System;
using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-088: osobny log odczytów wiadomości.</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261216090000_AddMessageReadEvents")]
public partial class AddMessageReadEvents : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MessageReadEvents",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Timestamp = table.Column<DateTime>(type: "TEXT", nullable: false),
                ActorUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                ActorName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                Channel = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                SourceIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                AdminOnly = table.Column<bool>(type: "INTEGER", nullable: false),
                MessageCount = table.Column<int>(type: "INTEGER", nullable: false),
                MessageId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Mailbox = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                Folder = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                ReceivedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                FromAddress = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                Subject = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                DetailsJson = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MessageReadEvents", x => x.Id);
            });

        migrationBuilder.CreateIndex(name: "IX_MessageReadEvents_Timestamp", table: "MessageReadEvents", column: "Timestamp");
        migrationBuilder.CreateIndex(name: "IX_MessageReadEvents_ActorUserId_Timestamp", table: "MessageReadEvents", columns: new[] { "ActorUserId", "Timestamp" });
        migrationBuilder.CreateIndex(name: "IX_MessageReadEvents_MessageId", table: "MessageReadEvents", column: "MessageId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "MessageReadEvents");
    }
}
