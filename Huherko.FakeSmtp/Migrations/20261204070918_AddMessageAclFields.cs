using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Huherko.FakeSmtp.Migrations
{
    /// <summary>
    /// Etap 5a (ADR-021): pola ACL na <c>Messages</c> i tabela <c>MessageRecipients</c>. Istniejące wiersze dostają
    /// <c>AclDataSource = 0</c> (Pending); uzupełnia je <c>Server.Acl.MessageAclBackfillService</c> w <c>Startup</c>
    /// zaraz po migracjach, bo normalizacja adresów (IDN, NFC) i parsowanie nagłówka From wymagają kodu .NET
    /// (ta sama logika co przy odbiorze wiadomości). Down usuwa kolumny i tabelę bez utraty danych upstream.
    /// </summary>
    public partial class AddMessageAclFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AclDataGaps",
                table: "Messages",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AclDataSource",
                table: "Messages",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "AuthenticatedUser",
                table: "Messages",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientAddress",
                table: "Messages",
                type: "TEXT",
                maxLength: 45,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "ClientAddressBytes",
                table: "Messages",
                type: "BLOB",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientName",
                table: "Messages",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EnvelopeFrom",
                table: "Messages",
                type: "TEXT",
                maxLength: 998,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EnvelopeFromDomain",
                table: "Messages",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HeaderFrom",
                table: "Messages",
                type: "TEXT",
                maxLength: 998,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HeaderFromDomain",
                table: "Messages",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LocalAddress",
                table: "Messages",
                type: "TEXT",
                maxLength: 45,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LocalPort",
                table: "Messages",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MessageIdHeader",
                table: "Messages",
                type: "TEXT",
                maxLength: 998,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MessageRecipients",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MessageId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Address = table.Column<string>(type: "TEXT", maxLength: 998, nullable: false),
                    NormalizedAddress = table.Column<string>(type: "TEXT", maxLength: 998, nullable: false),
                    Domain = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    IsDelivered = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MessageRecipients", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MessageRecipients_Messages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "Messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Messages_AclDataSource",
                table: "Messages",
                column: "AclDataSource");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_ClientAddressBytes",
                table: "Messages",
                column: "ClientAddressBytes");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_EnvelopeFrom",
                table: "Messages",
                column: "EnvelopeFrom");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_EnvelopeFromDomain",
                table: "Messages",
                column: "EnvelopeFromDomain");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_HeaderFrom",
                table: "Messages",
                column: "HeaderFrom");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_HeaderFromDomain",
                table: "Messages",
                column: "HeaderFromDomain");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_LocalPort",
                table: "Messages",
                column: "LocalPort");

            migrationBuilder.CreateIndex(
                name: "IX_MessageRecipients_Domain_MessageId",
                table: "MessageRecipients",
                columns: new[] { "Domain", "MessageId" });

            migrationBuilder.CreateIndex(
                name: "IX_MessageRecipients_MessageId_Kind_NormalizedAddress",
                table: "MessageRecipients",
                columns: new[] { "MessageId", "Kind", "NormalizedAddress" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MessageRecipients_NormalizedAddress_MessageId",
                table: "MessageRecipients",
                columns: new[] { "NormalizedAddress", "MessageId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MessageRecipients");

            migrationBuilder.DropIndex(
                name: "IX_Messages_AclDataSource",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_ClientAddressBytes",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_EnvelopeFrom",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_EnvelopeFromDomain",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_HeaderFrom",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_HeaderFromDomain",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_LocalPort",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "AclDataGaps",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "AclDataSource",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "AuthenticatedUser",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "ClientAddress",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "ClientAddressBytes",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "ClientName",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "EnvelopeFrom",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "EnvelopeFromDomain",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "HeaderFrom",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "HeaderFromDomain",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "LocalAddress",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "LocalPort",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "MessageIdHeader",
                table: "Messages");
        }
    }
}
