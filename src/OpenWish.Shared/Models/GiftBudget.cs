using System.Globalization;

namespace OpenWish.Shared.Models;

public static class GiftBudget
{
    // Budgets share the stored amount limit, so large-unit currencies such as VND or IDR stay comparable.
    public const decimal MaximumAmount = Currencies.MaximumAmount;

    public static bool IsValid(decimal amount) => amount is >= 0 and <= MaximumAmount;

    public static decimal? Parse(string? value) =>
        decimal.TryParse(
            value,
            NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out var amount) && IsValid(amount)
            ? amount
            : null;
}