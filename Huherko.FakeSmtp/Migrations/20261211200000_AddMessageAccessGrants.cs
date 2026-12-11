using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <inheritdoc />
public partial class AddMessageAccessGrants : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MessageAccessGrants",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                MessageId = table.Column<Guid>(type: "TEXT", nullable: false),
                UserId = table.Column<Guid>(type: "TEXT", nullable: true),
                UserGroupId = table.Column<long>(type: "INTEGER", nullable: true),
                GrantedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MessageAccessGrants", x => x.Id);
                table.ForeignKey(
                    name: "FK_MessageAccessGrants_AppUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AppUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_MessageAccessGrants_Messages_MessageId",
                    column: x => x.MessageId,
                    principalTable: "Messages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_MessageAccessGrants_UserGroups_UserGroupId",
                    column: x => x.UserGroupId,
                    principalTable: "UserGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_MessageAccessGrants_MessageId", table: "MessageAccessGrants", column: "MessageId");
        migrationBuilder.CreateIndex(name: "IX_MessageAccessGrants_UserId", table: "MessageAccessGrants", column: "UserId");
        migrationBuilder.CreateIndex(name: "IX_MessageAccessGrants_UserGroupId", table: "MessageAccessGrants", column: "UserGroupId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "MessageAccessGrants");
    }
}
