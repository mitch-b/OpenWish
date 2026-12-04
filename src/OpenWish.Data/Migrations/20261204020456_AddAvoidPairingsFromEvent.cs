using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenWish.Data.Migrations;

/// <inheritdoc />
public partial class _20261204020456_AddAvoidPairingsFromEvent : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "AvoidPairingsFromEventId",
            table: "Events",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Events_AvoidPairingsFromEventId",
            table: "Events",
            column: "AvoidPairingsFromEventId");

        migrationBuilder.AddForeignKey(
            name: "FK_Events_Events_AvoidPairingsFromEventId",
            table: "Events",
            column: "AvoidPairingsFromEventId",
            principalTable: "Events",
            principalColumn: "Id");

        // Copies made before this setting avoided their source's matches, so keep that for undrawn copies.
        migrationBuilder.Sql(
            """
            UPDATE "Events" AS e
            SET "AvoidPairingsFromEventId" = e."CopiedFromEventId"
            FROM "Events" AS source
            WHERE source."Id" = e."CopiedFromEventId"
              AND e."IsGiftExchange" AND e."NamesDrawnOn" IS NULL AND NOT e."Deleted"
              AND source."IsGiftExchange" AND source."NamesDrawnOn" IS NOT NULL;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Events_Events_AvoidPairingsFromEventId",
            table: "Events");

        migrationBuilder.DropIndex(
            name: "IX_Events_AvoidPairingsFromEventId",
            table: "Events");

        migrationBuilder.DropColumn(
            name: "AvoidPairingsFromEventId",
            table: "Events");
    }
}
