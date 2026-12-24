using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>
/// PERF-002: the index of the total/unread counters gets the columns that the access rules and the per-user state need, so that the counters are
/// read from the index alone. It replaces the narrower index of PERF-001.
/// </summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261224080000_AddMessageCountersIndex")]
public partial class AddMessageCountersIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Messages_MailboxId_MailboxFolderId_IsUnread", table: "Messages");
        migrationBuilder.CreateIndex(
            name: "IX_Messages_Counters",
            table: "Messages",
            columns: new[] { "MailboxId", "MailboxFolderId", "IsUnread", "AclDataSource", "AclDataGaps", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Messages_Counters", table: "Messages");
        migrationBuilder.CreateIndex(
            name: "IX_Messages_MailboxId_MailboxFolderId_IsUnread",
            table: "Messages",
            columns: new[] { "MailboxId", "MailboxFolderId", "IsUnread" });
    }
}
