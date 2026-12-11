using System.Text;
using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Models;

/// <summary>Formats the ideas a viewer can already see as plain text to paste into a message. Reservations and comments are never included.</summary>
public static class WishlistText
{
    public static string Build(string wishlistName, IEnumerable<WishlistItemModel> items, string? wishlistUrl = null)
    {
        var ideas = items
            .Where(item => !item.IsHiddenFromOwner && item.ReceivedOn is null && item.ArchivedOn is null)
            .ToList();

        var builder = new StringBuilder();
        builder.Append(wishlistName).Append('\n');
        foreach (var item in ideas)
        {
            builder.Append("- ").Append(item.Name);
            if (item.Price is { } price)
            {
                builder.Append(" (").Append(FormatPrice(price, item.PriceCurrency)).Append(')');
            }

            if (!string.IsNullOrWhiteSpace(item.Url))
            {
                builder.Append(" - ").Append(item.Url.Trim());
            }

            builder.Append('\n');
        }

        if (ideas.Count == 0)
        {
            builder.Append(UiText.Get("Copy.NoWishlistIdeas")).Append('\n');
        }

        if (!string.IsNullOrWhiteSpace(wishlistUrl))
        {
            builder.Append('\n').Append(wishlistUrl).Append('\n');
        }

        return builder.ToString();
    }

    private static string FormatPrice(decimal price, string? currency)
    {
        return UiText.Money(price, currency, includeCents: price != decimal.Truncate(price));
    }
}