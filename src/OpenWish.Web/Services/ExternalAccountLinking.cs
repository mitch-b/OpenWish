using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using OpenWish.Data.Entities;

namespace OpenWish.Web.Services;

/// <summary>
/// Rules for attaching an external sign-in to an existing local account by email address.
/// </summary>
public static class ExternalAccountLinking
{
    /// <summary>
    /// The claim a provider uses to vouch that it verified the email address it returned (OpenID Connect
    /// <c>email_verified</c>). Providers that omit it are never trusted to prove ownership of an address.
    /// </summary>
    public const string EmailVerifiedClaimType = "email_verified";

    public static bool IsEmailVerified(ClaimsPrincipal? principal) =>
        bool.TryParse(principal?.FindFirstValue(EmailVerifiedClaimType), out var verified) && verified;

    /// <summary>
    /// Hands an account whose email was never confirmed to the person who just proved they own that address.
    /// Whoever registered it may not be that person, so every credential they could have set is removed and
    /// the security stamp is rotated, which signs out any session before the account is confirmed and linked.
    /// </summary>
    public static async Task<IdentityResult> ClaimUnconfirmedAccountAsync(UserManager<ApplicationUser> users, ApplicationUser user)
    {
        if (await users.HasPasswordAsync(user) &&
            await users.RemovePasswordAsync(user) is { Succeeded: false } removedPassword)
        {
            return removedPassword;
        }

        foreach (var login in await users.GetLoginsAsync(user))
        {
            var removedLogin = await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey);
            if (!removedLogin.Succeeded)
            {
                return removedLogin;
            }
        }

        if (await users.GetTwoFactorEnabledAsync(user) &&
            await users.SetTwoFactorEnabledAsync(user, false) is { Succeeded: false } disabledTwoFactor)
        {
            return disabledTwoFactor;
        }

        if (await users.GetAuthenticatorKeyAsync(user) is not null &&
            await users.ResetAuthenticatorKeyAsync(user) is { Succeeded: false } resetAuthenticator)
        {
            return resetAuthenticator;
        }

        if (await users.CountRecoveryCodesAsync(user) > 0)
        {
            await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);
        }

        var confirmed = await users.ConfirmEmailAsync(user, await users.GenerateEmailConfirmationTokenAsync(user));
        if (!confirmed.Succeeded)
        {
            return confirmed;
        }

        // Failed password attempts against the removed password must not lock out the address owner.
        await users.ResetAccessFailedCountAsync(user);
        await users.SetLockoutEndDateAsync(user, null);
        return await users.UpdateSecurityStampAsync(user);
    }
}