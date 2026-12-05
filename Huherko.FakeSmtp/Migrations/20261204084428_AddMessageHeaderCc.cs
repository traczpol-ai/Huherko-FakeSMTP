using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations
{
    /// <inheritdoc />
    public partial class AddMessageHeaderCc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HeaderCc",
                table: "Messages",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            // Etap 7 (ADR-024): Cc istniejących wiadomości z listy "cc" w MimeMetadata (JSON uzupełniany przy starcie
            // od wersji upstream 2025-09). json_each dekoduje znaki ucieczki JSON; lower() SQLite zmienia tylko ASCII,
            // nowe wiadomości dostają pełną normalizację z MessageAclDataBuilder.
            migrationBuilder.Sql(@"
UPDATE Messages
SET HeaderCc = (
    SELECT substr(lower(group_concat(value, ', ')), 1, 4000)
    FROM json_each(Messages.MimeMetadata, '$.cc')
    WHERE type = 'text'
)
WHERE MimeMetadata IS NOT NULL AND json_valid(MimeMetadata) AND json_type(MimeMetadata, '$.cc') = 'array';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HeaderCc",
                table: "Messages");
        }
    }
}
