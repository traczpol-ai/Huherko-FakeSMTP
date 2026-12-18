using Huherko.FakeSmtp.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>QA-O3: index (MailboxFolderId, ReceivedDate) so that the message list does not scan and sort the whole folder.</summary>
[DbContext(typeof(FakeSmtpDbContext))]
[Migration("20261218090000_AddMessageFolderReceivedDateIndex")]
public partial class AddMessageFolderReceivedDateIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Messages_MailboxFolderId_ReceivedDate",
            table: "Messages",
            columns: new[] { "MailboxFolderId", "ReceivedDate" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Messages_MailboxFolderId_ReceivedDate", table: "Messages");
    }
}
