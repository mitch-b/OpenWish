using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenWish.Data.Migrations;

/// <inheritdoc />
public partial class _20261211063843_AddPublicWishlistSharing : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AllowGuestPurchases",
            table: "Wishlists",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "AllowGuestReservations",
            table: "Wishlists",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "PublicShareToken",
            table: "Wishlists",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "UserId",
            table: "ItemReservations",
            type: "text",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "text");

        migrationBuilder.AddColumn<string>(
            name: "GuestBrowserHash",
            table: "ItemReservations",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "GuestDisplayName",
            table: "ItemReservations",
            type: "character varying(80)",
            maxLength: 80,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Wishlists_PublicShareToken",
            table: "Wishlists",
            column: "PublicShareToken",
            unique: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_ItemReservations_OneReserver",
            table: "ItemReservations",
            sql: "(\"UserId\" IS NULL) <> (\"GuestBrowserHash\" IS NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "ItemReservations" WHERE "UserId" IS NULL) THEN
                    RAISE EXCEPTION 'Cannot remove public wishlist sharing while guest reservation records exist.';
                END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "IX_Wishlists_PublicShareToken",
            table: "Wishlists");

        migrationBuilder.DropCheckConstraint(
            name: "CK_ItemReservations_OneReserver",
            table: "ItemReservations");

        migrationBuilder.DropColumn(
            name: "AllowGuestPurchases",
            table: "Wishlists");

        migrationBuilder.DropColumn(
            name: "AllowGuestReservations",
            table: "Wishlists");

        migrationBuilder.DropColumn(
            name: "PublicShareToken",
            table: "Wishlists");

        migrationBuilder.DropColumn(
            name: "GuestBrowserHash",
            table: "ItemReservations");

        migrationBuilder.DropColumn(
            name: "GuestDisplayName",
            table: "ItemReservations");

        migrationBuilder.AlterColumn<string>(
            name: "UserId",
            table: "ItemReservations",
            type: "text",
            nullable: false,
            defaultValue: "",
            oldClrType: typeof(string),
            oldType: "text",
            oldNullable: true);
    }
}
