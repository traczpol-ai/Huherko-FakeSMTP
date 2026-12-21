using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>
/// PERF-001: the message list orders by (ReceivedDate, Id) inside one folder, but the QA-O3 index lacked Id, so SQLite scanned and sorted every
/// message of the folder for each page (p95 grew linearly with the number of messages). The index now ends with Id; a second, covering index
/// serves the per-folder total/unread counters.
/// </summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261220180000_AddMessageListPerformanceIndexes")]
public partial class AddMessageListPerformanceIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Messages_MailboxFolderId_ReceivedDate", table: "Messages");
        migrationBuilder.CreateIndex(
            name: "IX_Messages_MailboxFolderId_ReceivedDate_Id",
            table: "Messages",
            columns: new[] { "MailboxFolderId", "ReceivedDate", "Id" });
        migrationBuilder.CreateIndex(
            name: "IX_Messages_MailboxId_ReceivedDate_Id",
            table: "Messages",
            columns: new[] { "MailboxId", "ReceivedDate", "Id" });
        migrationBuilder.CreateIndex(
            name: "IX_Messages_MailboxId_MailboxFolderId_IsUnread",
            table: "Messages",
            columns: new[] { "MailboxId", "MailboxFolderId", "IsUnread" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Messages_MailboxId_MailboxFolderId_IsUnread", table: "Messages");
        migrationBuilder.DropIndex(name: "IX_Messages_MailboxId_ReceivedDate_Id", table: "Messages");
        migrationBuilder.DropIndex(name: "IX_Messages_MailboxFolderId_ReceivedDate_Id", table: "Messages");
        migrationBuilder.CreateIndex(
            name: "IX_Messages_MailboxFolderId_ReceivedDate",
            table: "Messages",
            columns: new[] { "MailboxFolderId", "ReceivedDate" });
    }
}
