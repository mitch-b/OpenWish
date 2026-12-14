using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services.Administration;

/// <summary>
/// Answers who administers the server. Someone is an administrator when they hold the Identity role, or when their
/// confirmed email is listed in <c>OpenWishSettings:Administrators</c>. Both are read from the database on every check,
/// so a change takes effect without signing in again.
/// </summary>
internal static class AdministratorDirectory
{
    public static readonly string NormalizedRoleName = OpenWishAuthorization.AdministratorRole.ToUpperInvariant();

    public static string[] ConfiguredEmails(OpenWishSettings settings) =>
        [.. settings.Administrators
            .SelectMany(entry => (entry ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(email => email.Contains('@'))
            .Select(Normalize)
            .Distinct(StringComparer.Ordinal)];

    // Identity's default normalizer upper-cases with the invariant culture.
    public static string Normalize(string email) => email.Trim().ToUpperInvariant();

    public static IQueryable<string> GrantedAdministratorIds(ApplicationDbContext context) =>
        from userRole in context.UserRoles
        join role in context.Roles on userRole.RoleId equals role.Id
        where role.NormalizedName == NormalizedRoleName
        select userRole.UserId;

    public static IQueryable<ApplicationUser> Administrators(ApplicationDbContext context, string[] configuredEmails)
    {
        var granted = GrantedAdministratorIds(context);
        return context.Users.Where(user =>
            granted.Contains(user.Id) ||
            (user.EmailConfirmed && user.NormalizedEmail != null && configuredEmails.Contains(user.NormalizedEmail)));
    }

    public static async Task<AdministratorSource> GetSourceAsync(
        ApplicationDbContext context, string userId, string[] configuredEmails, CancellationToken cancellationToken)
    {
        var user = await context.Users.AsNoTracking()
            .Where(candidate => candidate.Id == userId)
            .Select(candidate => new { candidate.EmailConfirmed, candidate.NormalizedEmail })
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null)
        {
            return AdministratorSource.None;
        }

        if (user.EmailConfirmed && user.NormalizedEmail is not null && configuredEmails.Contains(user.NormalizedEmail))
        {
            return AdministratorSource.Configuration;
        }

        return await GrantedAdministratorIds(context).AnyAsync(id => id == userId, cancellationToken)
            ? AdministratorSource.Granted
            : AdministratorSource.None;
    }

    public static async Task<string> EnsureRoleAsync(ApplicationDbContext context, CancellationToken cancellationToken)
    {
        var roleId = await context.Roles
            .Where(role => role.NormalizedName == NormalizedRoleName)
            .Select(role => role.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (roleId is not null)
        {
            return roleId;
        }

        var created = new IdentityRole(OpenWishAuthorization.AdministratorRole)
        {
            NormalizedName = NormalizedRoleName,
            ConcurrencyStamp = Guid.NewGuid().ToString()
        };
        context.Roles.Add(created);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return created.Id;
        }
        catch (DbUpdateException)
        {
            // Another request created the role first; use theirs.
            context.Entry(created).State = EntityState.Detached;
            return await context.Roles
                .Where(role => role.NormalizedName == NormalizedRoleName)
                .Select(role => role.Id)
                .FirstAsync(cancellationToken);
        }
    }
}