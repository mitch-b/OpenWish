namespace OpenWish.Application.Models.Configuration;

/// <summary>Hourly limits for account confirmation, email change, and password reset messages.</summary>
public record AccountEmailSettings
{
    /// <summary>Messages the whole instance may send in an hour.</summary>
    public int HourlyLimit { get; set; } = 200;

    /// <summary>
    /// Messages one network source may trigger in an hour, so a single client cannot use the whole
    /// instance limit. IPv6 clients are grouped by their /64 network.
    /// </summary>
    public int HourlyLimitPerSource { get; set; } = 10;
}