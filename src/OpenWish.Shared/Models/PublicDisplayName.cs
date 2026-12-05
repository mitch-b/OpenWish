using System.Globalization;
using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Models;

/// <summary>Chooses a name that is safe to show to other people; sign-up stores emails as usernames.</summary>
public static class PublicDisplayName
{
    public static string From(string? userName, string fallback) =>
        string.IsNullOrWhiteSpace(userName) || userName.Contains('@')
            ? fallback
            : userName.Trim();

    public static string ForGiftRecipient(string? userName, string? groupName)
    {
        var name = From(groupName, string.Empty);
        if (name.Length > 0)
        {
            return name;
        }
        name = From(userName, string.Empty);
        if (name.Length > 0)
        {
            return name;
        }
        // Email-as-username accounts have no separate name; show their handle, not their email.
        return From(Handle(userName), UiText.Get("Web.InvitedGuest"));
    }

    /// <summary>Names the signed-in person for their own account menu, e.g. "jamie.rivera@…" becomes "Jamie Rivera".</summary>
    public static string ForAccount(string? userName)
    {
        var name = From(userName, string.Empty);
        if (name.Length > 0)
        {
            return name;
        }
        var handle = From(Handle(userName), string.Empty);
        return handle.Length > 0
            ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(handle)
            : userName?.Trim() ?? string.Empty;
    }

    private static string? Handle(string? userName) =>
        userName?.Split('@')[0].Replace('.', ' ').Replace('_', ' ').Replace('-', ' ');
}