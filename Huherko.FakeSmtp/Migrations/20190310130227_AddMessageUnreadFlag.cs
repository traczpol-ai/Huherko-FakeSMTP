using Microsoft.EntityFrameworkCore.Migrations;

namespace Huherko.FakeSmtp.Migrations
{
    public partial class AddMessageUnreadFlag : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsUnread",
                table: "Messages",
                nullable: false,
                defaultValue: false);
        }
    }
}
