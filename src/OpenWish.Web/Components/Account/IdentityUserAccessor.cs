using Microsoft.AspNetCore.Identity;
using OpenWish.Data.Entities;
using OpenWish.Shared.Localization;

namespace OpenWish.Web.Components.Account;

internal sealed class IdentityUserAccessor(UserManager<ApplicationUser> userManager, IdentityRedirectManager redirectManager)
{
    public async Task<ApplicationUser> GetRequiredUserAsync(HttpContext context)
    {
        var user = await userManager.GetUserAsync(context.User);

        if (user is null)
        {
            redirectManager.RedirectToWithStatus("Account/InvalidUser", "Error: " + UiText.Get("Account.UnableToLoadUser", userManager.GetUserId(context.User)), context);
        }

        return user;
    }
}