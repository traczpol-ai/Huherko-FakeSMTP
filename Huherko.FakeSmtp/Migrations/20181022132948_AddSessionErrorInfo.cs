using System;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Huherko.FakeSmtp.Migrations
{
    public partial class AddSessionErrorInfo : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SessionError",
                table: "Sessions",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SessionErrorType",
                table: "Sessions",
                nullable: true);

            
        }
        
    }
}
