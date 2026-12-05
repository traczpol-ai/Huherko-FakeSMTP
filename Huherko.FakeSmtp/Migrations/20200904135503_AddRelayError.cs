using Microsoft.EntityFrameworkCore.Migrations;

namespace Huherko.FakeSmtp.Migrations
{
    public partial class AddRelayError : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RelayError",
                table: "Messages",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RelayError",
                table: "Messages");
        }
    }
}
