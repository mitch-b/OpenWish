using System.Text;
using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Models;

/// <summary>Formats the caller's still-to-buy gifts as a plain-text shopping list to take to the store.</summary>
public static class GiftPlanText
{
    public static string Build(GiftPlanModel plan, DateTimeOffset now, string? defaultCurrency = null)
    {
        var builder = new StringBuilder(UiText.Get("Copy.GiftShoppingList")).Append('\n');
        var recipients = plan.GetRecipientsToBuy(now);
        if (recipients.Count == 0)
        {
            return builder.Append(UiText.Get("Copy.NothingToBuy")).Append('\n').ToString();
        }

        foreach (var recipient in recipients)
        {
            AppendRecipient(builder.Append('\n'), recipient, now);
        }

        builder.Append('\n').Append(UiText.Get("Copy.EstimatedToBuy")).Append(UiText.MoneyTotals(plan.ToBuyTotals, defaultCurrency));
        if (recipients.Sum(recipient => recipient.UnpricedCount) is var unpriced and > 0)
        {
            builder.Append(" (").Append(UiText.Plural("Count.UnpricedGifts", unpriced)).Append(')');
        }

        return builder.Append('\n').ToString();
    }

    /// <summary>Formats one person's still-to-buy gifts, for shopping for them on their own.</summary>
    public static string BuildForRecipient(GiftPlanRecipientModel recipient, DateTimeOffset now, string? defaultCurrency = null)
    {
        var remaining = recipient with { Items = recipient.Items.Where(item => !item.IsPurchased).ToList() };
        var builder = new StringBuilder(UiText.Get("Copy.GiftsFor", recipient.RecipientName));
        if (remaining.Items.Count == 0)
        {
            return builder.Append('\n').Append(UiText.Get("Copy.NothingToBuy")).Append('\n').ToString();
        }

        AppendRecipient(builder, remaining, now, includeName: false);
        builder.Append('\n').Append(UiText.Get("Copy.EstimatedToBuy")).Append(UiText.MoneyTotals(remaining.Totals, defaultCurrency));
        if (remaining.UnpricedCount > 0)
        {
            builder.Append(" (").Append(UiText.Plural("Count.UnpricedGifts", remaining.UnpricedCount)).Append(')');
        }

        return builder.Append('\n').ToString();
    }

    private static void AppendRecipient(StringBuilder builder, GiftPlanRecipientModel recipient, DateTimeOffset now, bool includeName = true)
    {
        if (includeName)
        {
            builder.Append(recipient.RecipientName);
        }
        if (recipient.GetNextOccasion(now) is { } occasion && !EventCountdown.IsPast(occasion, now))
        {
            builder.Append(" (").Append(EventCountdown.Badge(occasion, now).ToLowerInvariant()).Append(')');
        }

        builder.Append('\n');
        foreach (var item in recipient.Items)
        {
            builder.Append("- ").Append(item.ItemName);
            if (item.Price is { } price)
            {
                builder.Append(" (").Append(UiText.Money(price, item.PriceCurrency)).Append(')');
            }

            if (!string.IsNullOrWhiteSpace(item.Url))
            {
                builder.Append(" - ").Append(item.Url.Trim());
            }

            builder.Append('\n');
        }
    }

}