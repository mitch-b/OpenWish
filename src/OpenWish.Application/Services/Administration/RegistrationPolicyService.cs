using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services.Administration;

public sealed class RegistrationPolicyService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IOptions<OpenWishSettings> settings,
    ILogger<RegistrationPolicyService> logger) : IRegistrationPolicyService
{
    public async Task<RegistrationAvailability> GetAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await GetAvailabilityAsync(context, cancellationToken);
    }

    public async Task<bool> CanRegisterAsync(string email, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var availability = await GetAvailabilityAsync(context, cancellationToken);
        return availability.EffectiveMode switch
        {
            RegistrationMode.Open => true,
            RegistrationMode.InviteOnly => !string.IsNullOrWhiteSpace(email) && await HasPendingInvitationAsync(context, email, cancellationToken),
            _ => false
        };
    }

    public async Task<bool> TryGrantFirstRunAdministratorAsync(string userId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // Only the sole account on a server without an administrator qualifies. If two people sign up at the same
        // moment, each sees the other's account and neither is promoted; the operator then names one in configuration.
        var accounts = await context.Users.Select(user => user.Id).Take(2).ToListAsync(cancellationToken);
        if (accounts is not [var onlyAccount] || onlyAccount != userId)
        {
            return false;
        }

        if (await AdministratorDirectory.GrantedAdministratorIds(context).AnyAsync(cancellationToken))
        {
            return false;
        }

        var roleId = await AdministratorDirectory.EnsureRoleAsync(context, cancellationToken);
        context.UserRoles.Add(new IdentityUserRole<string> { UserId = userId, RoleId = roleId });
        await context.SaveChangesAsync(cancellationToken);
        logger.LogInformation("The first account on this server was made its administrator.");
        return true;
    }

    internal static async Task<RegistrationMode> ReadModeAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        var stored = await context.InstanceSettings.AsNoTracking()
            .Where(row => row.Id == InstanceSettings.SingletonId)
            .Select(row => row.RegistrationMode)
            .FirstOrDefaultAsync(cancellationToken);
        // An unknown value fails open to the long-standing behavior rather than locking people out after a downgrade.
        return Enum.TryParse<RegistrationMode>(stored, ignoreCase: true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : RegistrationMode.Open;
    }

    private static async Task<RegistrationAvailability> GetAvailabilityAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        var isFirstRun = !await context.Users.AnyAsync(cancellationToken);
        return new RegistrationAvailability(await ReadModeAsync(context, cancellationToken), isFirstRun);
    }

    private static async Task<bool> HasPendingInvitationAsync(ApplicationDbContext context, string email, CancellationToken cancellationToken)
    {
        var normalized = AdministratorDirectory.Normalize(email);

        var friendInvite = await context.PendingFriendInvites.AnyAsync(invite =>
            !invite.Deleted &&
            invite.Status == "Pending" &&
            invite.Email.ToUpper() == normalized, cancellationToken);
        if (friendInvite)
        {
            return true;
        }

        // An event invitation that has not been declined, including one a guest already accepted without an account.
        return await context.EventUsers.AnyAsync(participant =>
            !participant.Deleted &&
            participant.UserId == null &&
            participant.Status != "Rejected" &&
            participant.InviteeEmail != null &&
            participant.InviteeEmail.ToUpper() == normalized &&
            participant.Event != null && !participant.Event.Deleted, cancellationToken);
    }
}