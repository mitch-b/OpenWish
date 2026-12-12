namespace OpenWish.Shared.Models;

/// <summary>What a shopper's reserved gifts add up to, measured against an optional budget.</summary>
public record ReservedSpend(decimal Total, int UnpricedCount, decimal? Budget)
{
    public IReadOnlyList<CurrencyTotal> Totals { get; init; } = [];

    public static ReservedSpend From(IEnumerable<decimal?> prices, decimal? budget) =>
        From(prices.Select(price => (price, (string?)null)), budget, null);

    public static ReservedSpend From(IEnumerable<(decimal? Price, string? Currency)> prices, decimal? budget, string? budgetCurrency)
    {
        var list = prices.ToList();
        var totals = CurrencyTotal.Sum(list);
        return new ReservedSpend(CurrencyTotal.For(totals, budgetCurrency), list.Count(item => item.Price is null), budget)
        {
            Totals = totals
        };
    }

    public bool HasBudget => Budget is not null;

    public decimal Remaining => (Budget ?? 0m) - Total;

    public bool IsOverBudget => Budget is { } budget && Total > budget;
}