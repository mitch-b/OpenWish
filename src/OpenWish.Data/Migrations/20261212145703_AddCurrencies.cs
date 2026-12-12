using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenWish.Data.Migrations;

/// <inheritdoc />
public partial class _20261212145703_AddCurrencies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<decimal>(
            name: "Price",
            table: "WishlistItems",
            type: "numeric(13,4)",
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "numeric(11,2)",
            oldNullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PriceCurrency",
            table: "WishlistItems",
            type: "character varying(3)",
            maxLength: 3,
            nullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "Budget",
            table: "GiftExchanges",
            type: "numeric(13,4)",
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "numeric(11,2)",
            oldNullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BudgetCurrency",
            table: "GiftExchanges",
            type: "character varying(3)",
            maxLength: 3,
            nullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "Budget",
            table: "Events",
            type: "numeric(13,4)",
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "numeric(11,2)",
            oldNullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BudgetCurrency",
            table: "Events",
            type: "character varying(3)",
            maxLength: 3,
            nullable: true);

        migrationBuilder.Sql("""
            UPDATE "WishlistItems" SET "PriceCurrency" = 'USD' WHERE "Price" IS NOT NULL;
            UPDATE "GiftExchanges" SET "BudgetCurrency" = 'USD' WHERE "Budget" IS NOT NULL;
            UPDATE "Events" SET "BudgetCurrency" = 'USD' WHERE "Budget" IS NOT NULL;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PriceCurrency",
            table: "WishlistItems");

        migrationBuilder.DropColumn(
            name: "BudgetCurrency",
            table: "GiftExchanges");

        migrationBuilder.DropColumn(
            name: "BudgetCurrency",
            table: "Events");

        migrationBuilder.AlterColumn<decimal>(
            name: "Price",
            table: "WishlistItems",
            type: "numeric(11,2)",
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "numeric(13,4)",
            oldNullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "Budget",
            table: "GiftExchanges",
            type: "numeric(11,2)",
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "numeric(13,4)",
            oldNullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "Budget",
            table: "Events",
            type: "numeric(11,2)",
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "numeric(13,4)",
            oldNullable: true);
    }
}
