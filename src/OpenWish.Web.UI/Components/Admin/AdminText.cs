using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;

namespace OpenWish.Web.UI.Components.Admin;

internal static class AdminText
{
    public static string ModeName(RegistrationMode mode) => mode switch
    {
        RegistrationMode.InviteOnly => UiText.Get("Admin.ModeInviteOnly"),
        RegistrationMode.Closed => UiText.Get("Admin.ModeClosed"),
        _ => UiText.Get("Admin.ModeOpen")
    };

    public static string ModeHelp(RegistrationMode mode) => mode switch
    {
        RegistrationMode.InviteOnly => UiText.Get("Admin.ModeInviteOnlyHelp"),
        RegistrationMode.Closed => UiText.Get("Admin.ModeClosedHelp"),
        _ => UiText.Get("Admin.ModeOpenHelp")
    };
}