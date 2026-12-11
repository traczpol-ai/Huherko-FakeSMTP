using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <inheritdoc />
public partial class AddUserMailState : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "UserFolders",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                ParentId = table.Column<Guid>(type: "TEXT", nullable: true),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserFolders", x => x.Id);
                table.ForeignKey(
                    name: "FK_UserFolders_AppUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AppUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_UserFolders_UserFolders_ParentId",
                    column: x => x.ParentId,
                    principalTable: "UserFolders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserMessageStates",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                MessageId = table.Column<Guid>(type: "TEXT", nullable: false),
                IsRead = table.Column<bool>(type: "INTEGER", nullable: true),
                IsImportant = table.Column<bool>(type: "INTEGER", nullable: false),
                Categories = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                IsRemoved = table.Column<bool>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserMessageStates", x => new { x.UserId, x.MessageId });
                table.ForeignKey(
                    name: "FK_UserMessageStates_AppUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AppUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_UserMessageStates_Messages_MessageId",
                    column: x => x.MessageId,
                    principalTable: "Messages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserMessageFolders",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                MessageId = table.Column<Guid>(type: "TEXT", nullable: false),
                FolderId = table.Column<Guid>(type: "TEXT", nullable: false),
                AddedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserMessageFolders", x => new { x.UserId, x.MessageId, x.FolderId });
                table.ForeignKey(
                    name: "FK_UserMessageFolders_Messages_MessageId",
                    column: x => x.MessageId,
                    principalTable: "Messages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_UserMessageFolders_UserFolders_FolderId",
                    column: x => x.FolderId,
                    principalTable: "UserFolders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_UserFolders_ParentId", table: "UserFolders", column: "ParentId");
        migrationBuilder.CreateIndex(name: "IX_UserFolders_UserId_ParentId", table: "UserFolders", columns: new[] { "UserId", "ParentId" });
        migrationBuilder.CreateIndex(name: "IX_UserMessageStates_MessageId", table: "UserMessageStates", column: "MessageId");
        migrationBuilder.CreateIndex(name: "IX_UserMessageFolders_FolderId", table: "UserMessageFolders", column: "FolderId");
        migrationBuilder.CreateIndex(name: "IX_UserMessageFolders_MessageId", table: "UserMessageFolders", column: "MessageId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "UserMessageFolders");
        migrationBuilder.DropTable(name: "UserMessageStates");
        migrationBuilder.DropTable(name: "UserFolders");
    }
}
