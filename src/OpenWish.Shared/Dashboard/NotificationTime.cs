using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Dashboard;

/// <summary>Describes when a notification arrived in words that do not depend on a time zone.</summary>
public static class NotificationTime
{
    public static string Describe(DateTimeOffset date, DateTimeOffset now)
    {
        var elapsed = now - date;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return UiText.Get("Relative.Now");
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return UiText.Get("Relative.MinutesAgo", (int)elapsed.TotalMinutes);
        }

        if (elapsed < TimeSpan.FromDays(1))
        {
            var hours = (int)elapsed.TotalHours;
            return UiText.Plural("Relative.HoursAgo", hours);
        }

        if (elapsed < TimeSpan.FromDays(7))
        {
            var days = (int)elapsed.TotalDays;
            return UiText.Plural("Relative.DaysAgo", days);
        }

        var format = date.Year == now.Year ? "Date.MonthDayShort" : "Date.ShortDate";
        return date.UtcDateTime.ToString(UiText.Get(format));
    }
}