using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Services;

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

    /// <summary>Google's <c>hd</c> claim: the Google Workspace domain that manages the account.</summary>
    public const string HostedDomainClaimType = "hd";

    private static readonly string[] _googleConsumerDomains = ["gmail.com", "googlemail.com"];

    /// <summary>
    /// Whether the provider proves this person currently owns the email address it returned.
    /// </summary>
    public static bool IsEmailVerified(ExternalLoginInfo info)
    {
        var principal = info.Principal;
        if (!bool.TryParse(principal?.FindFirstValue(EmailVerifiedClaimType), out var verified) || !verified)
        {
            return false;
        }

        if (!string.Equals(info.LoginProvider, GoogleDefaults.AuthenticationScheme, StringComparison.Ordinal))
        {
            return true;
        }

        // Google verified other addresses once, but they may have changed hands since. It is authoritative
        // only for Gmail and for Google Workspace accounts on their own domain.
        var email = principal!.FindFirstValue(ClaimTypes.Email);
        var at = email?.LastIndexOf('@') ?? -1;
        if (at < 0)
        {
            return false;
        }

        var domain = email![(at + 1)..];
        return _googleConsumerDomains.Contains(domain, StringComparer.OrdinalIgnoreCase) ||
            string.Equals(principal.FindFirstValue(HostedDomainClaimType), domain, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Hands an account whose email was never confirmed to the person who just proved they own that address.
    /// Whoever registered it may not be that person, so every credential they could have set is removed,
    /// friendships formed before confirmation (such as through an invitation link) end, and the security stamp
    /// is rotated, which signs out any session before the account is confirmed and linked.
    /// </summary>
    public static async Task<IdentityResult> ClaimUnconfirmedAccountAsync(
        UserManager<ApplicationUser> users,
        IDbContextFactory<ApplicationDbContext> contextFactory,
        IFriendService friends,
        ApplicationUser user)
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

        List<string> friendIds;
        await using (var context = await contextFactory.CreateDbContextAsync())
        {
            friendIds = await context.Friends
                .Where(f => !f.Deleted && (f.UserId == user.Id || f.FriendUserId == user.Id))
                .Select(f => f.UserId == user.Id ? f.FriendUserId : f.UserId)
                .Distinct()
                .ToListAsync();
        }

        foreach (var friendId in friendIds)
        {
            await friends.RemoveFriendAsync(user.Id, friendId);
        }

        // Confirmation is the commit point: until it succeeds the account stays unconfirmed, so a failed or
        // interrupted claim is simply redone in full on the next verified sign-in. An invitation that adds a
        // friendship after the snapshot above changes the concurrency stamp, which makes this update fail.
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