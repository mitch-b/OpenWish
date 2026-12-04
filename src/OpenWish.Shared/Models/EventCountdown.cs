using OpenWish.Shared.Dashboard;
using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Models;

public static class EventCountdown
{
    /// <summary>
    /// Describes how far away an occasion is by calendar day in the shopper's time zone, or null when it
    /// has already passed.
    /// </summary>
    public static string? Describe(DateTimeOffset occasion, DateTimeOffset now, TimeZoneInfo shopperTimeZone)
    {
        var days = (TimeZoneInfo.ConvertTime(occasion, shopperTimeZone).Date
            - TimeZoneInfo.ConvertTime(now, shopperTimeZone).Date).Days;
        return days switch
        {
            < 0 => null,
            0 => UiText.Get("Relative.Today"),
            1 => UiText.Get("Relative.Tomorrow"),
            _ => UiText.Plural("Relative.InDays", days)
        };
    }

    /// <summary>A short badge label counted on the event's own calendar, matching the date shown on its card.</summary>
    public static string Badge(DateTimeOffset date, DateTimeOffset now)
    {
        var days = DashboardWelcome.GetDaysUntil(date, now);
        return days switch
        {
            0 => UiText.Get("Relative.TodayTitle"),
            1 => UiText.Get("Relative.TomorrowTitle"),
            > 1 and < 60 => UiText.Plural("Relative.InDaysTitle", days),
            >= 60 => UiText.Plural("Relative.InMonths", days / 30),
            -1 => UiText.Get("Relative.Yesterday"),
            _ => UiText.Get("Relative.PastEvent")
        };
    }

    public static bool IsPast(DateTimeOffset date, DateTimeOffset now) => DashboardWelcome.GetDaysUntil(date, now) < 0;
}