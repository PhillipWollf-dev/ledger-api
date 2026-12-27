using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Ledger.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SafeRetriesReversalsAndAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "JournalEntries",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReversesEntryId",
                table: "JournalEntries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "Accounts",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateTable(
                name: "AuditEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Action = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Changes = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditEvents_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_ReversesEntryId",
                table: "JournalEntries",
                column: "ReversesEntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_UserId_IdempotencyKey",
                table: "JournalEntries",
                columns: new[] { "UserId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_UserId_EntityId",
                table: "AuditEvents",
                columns: new[] { "UserId", "EntityId" });

            migrationBuilder.AddForeignKey(
                name: "FK_JournalEntries_JournalEntries_ReversesEntryId",
                table: "JournalEntries",
                column: "ReversesEntryId",
                principalTable: "JournalEntries",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // History is append-only in the database too, not just in the API.
            migrationBuilder.Sql("""
                CREATE FUNCTION forbid_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION '% rows are permanent and cannot be changed or deleted', TG_TABLE_NAME
                        USING ERRCODE = 'restrict_violation';
                END $$;

                CREATE TRIGGER is_permanent BEFORE UPDATE OR DELETE ON "JournalEntries"
                    FOR EACH ROW EXECUTE FUNCTION forbid_change();
                CREATE TRIGGER is_permanent BEFORE UPDATE OR DELETE ON "JournalLines"
                    FOR EACH ROW EXECUTE FUNCTION forbid_change();
                CREATE TRIGGER is_permanent BEFORE UPDATE OR DELETE ON "AuditEvents"
                    FOR EACH ROW EXECUTE FUNCTION forbid_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER is_permanent ON "AuditEvents";
                DROP TRIGGER is_permanent ON "JournalLines";
                DROP TRIGGER is_permanent ON "JournalEntries";
                DROP FUNCTION forbid_change();
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_JournalEntries_JournalEntries_ReversesEntryId",
                table: "JournalEntries");

            migrationBuilder.DropTable(
                name: "AuditEvents");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_ReversesEntryId",
                table: "JournalEntries");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_UserId_IdempotencyKey",
                table: "JournalEntries");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "JournalEntries");

            migrationBuilder.DropColumn(
                name: "ReversesEntryId",
                table: "JournalEntries");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "Accounts");
        }
    }
}
