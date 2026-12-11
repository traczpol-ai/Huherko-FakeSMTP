using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations;

/// <summary>ADR-056: reguły dostępu mogą należeć do grupy użytkowników (UserId staje się opcjonalne, dokładnie jedno z UserId/UserGroupId).</summary>
public partial class AddGroupAccessRules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_AccessRuleGroups_AppUsers_UserId",
            table: "AccessRuleGroups");

        migrationBuilder.AlterColumn<System.Guid>(
            name: "UserId",
            table: "AccessRuleGroups",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(System.Guid),
            oldType: "TEXT");

        migrationBuilder.AddColumn<long>(
            name: "UserGroupId",
            table: "AccessRuleGroups",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_AccessRuleGroups_UserGroupId",
            table: "AccessRuleGroups",
            column: "UserGroupId");

        migrationBuilder.AddCheckConstraint(
            name: "CK_AccessRuleGroups_Owner",
            table: "AccessRuleGroups",
            sql: "(\"UserId\" IS NOT NULL) <> (\"UserGroupId\" IS NOT NULL)");

        migrationBuilder.AddForeignKey(
            name: "FK_AccessRuleGroups_AppUsers_UserId",
            table: "AccessRuleGroups",
            column: "UserId",
            principalTable: "AppUsers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_AccessRuleGroups_UserGroups_UserGroupId",
            table: "AccessRuleGroups",
            column: "UserGroupId",
            principalTable: "UserGroups",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Reguły grup nie mają odpowiednika w poprzednim schemacie (UserId był wymagany): są usuwane.
        migrationBuilder.Sql("DELETE FROM \"AccessRuleGroups\" WHERE \"UserGroupId\" IS NOT NULL;");

        migrationBuilder.DropForeignKey(
            name: "FK_AccessRuleGroups_AppUsers_UserId",
            table: "AccessRuleGroups");

        migrationBuilder.DropForeignKey(
            name: "FK_AccessRuleGroups_UserGroups_UserGroupId",
            table: "AccessRuleGroups");

        migrationBuilder.DropCheckConstraint(
            name: "CK_AccessRuleGroups_Owner",
            table: "AccessRuleGroups");

        migrationBuilder.DropIndex(
            name: "IX_AccessRuleGroups_UserGroupId",
            table: "AccessRuleGroups");

        migrationBuilder.DropColumn(
            name: "UserGroupId",
            table: "AccessRuleGroups");

        migrationBuilder.AlterColumn<System.Guid>(
            name: "UserId",
            table: "AccessRuleGroups",
            type: "TEXT",
            nullable: false,
            defaultValue: new System.Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(System.Guid),
            oldType: "TEXT",
            oldNullable: true);

        migrationBuilder.AddForeignKey(
            name: "FK_AccessRuleGroups_AppUsers_UserId",
            table: "AccessRuleGroups",
            column: "UserId",
            principalTable: "AppUsers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }
}
