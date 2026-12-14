using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenWish.Application.Converters;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services;

public class WishlistSharingService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IActivityService activityService,
    ILogger<WishlistSharingService> logger) : IWishlistSharingService
{
    private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = contextFactory;
    private readonly IActivityService _activityService = activityService;
    private readonly ILogger<WishlistSharingService> _logger = logger;

    public async Task<WishlistPermissionModel> ShareWishlistByPublicIdAsync(
        string wishlistPublicId, string userId, string permissionType, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await WishlistAccess.RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId, _logger);

        // Check if permission already exists
        var existingPermission = await context.WishlistPermissions
            .FirstOrDefaultAsync(wp => wp.WishlistId == wishlist.Id && wp.UserId == userId && wp.CircleId == null && !wp.Deleted);

        if (existingPermission != null)
        {
            existingPermission.PermissionType = permissionType;
            existingPermission.UpdatedOn = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();

            var updatedModel = existingPermission.ToModel();
            return updatedModel;
        }

        // Create new permission
        var newPermission = new WishlistPermission
        {
            WishlistId = wishlist.Id,
            UserId = userId,
            PermissionType = permissionType,
            CreatedOn = DateTimeOffset.UtcNow,
            UpdatedOn = DateTimeOffset.UtcNow
        };

        context.WishlistPermissions.Add(newPermission);
        await context.SaveChangesAsync();

        // Log activity
        await _activityService.LogActivityAsync(
            wishlist.OwnerId,
            "WishlistShared",
            $"Shared wishlist: {wishlist.Name} with user",
            wishlist.Id);

        return newPermission.ToModel();
    }

    public async Task<IEnumerable<WishlistPermissionModel>> GetWishlistPermissionsByPublicIdAsync(
        string wishlistPublicId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await WishlistAccess.RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId, _logger);
        var permissions = await context.WishlistPermissions
            .Include(wp => wp.User)
            .Where(wp => wp.WishlistId == wishlist.Id && wp.UserId != null && !wp.Deleted)
            .ToListAsync();

        // A person can hold a manual grant and circle grants; list each person once, preferring the manual one.
        var onePerPerson = permissions
            .GroupBy(wp => wp.UserId)
            .Select(group => group.OrderBy(wp => wp.CircleId.HasValue).First())
            .ToList();
        return onePerPerson.Select(entity => entity.ToModel()).ToList();
    }

    public async Task<bool> RemoveWishlistPermissionByPublicIdAsync(
        string wishlistPublicId, string userId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await WishlistAccess.RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId, _logger);
        var permission = await context.WishlistPermissions
            .FirstOrDefaultAsync(wp => wp.WishlistId == wishlist.Id && wp.UserId == userId && wp.CircleId == null && !wp.Deleted);

        if (permission == null)
        {
            return false;
        }

        permission.Deleted = true;
        permission.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<IEnumerable<ApplicationUserModel>> GetFriendsWithAccessByPublicIdAsync(
        string wishlistPublicId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await WishlistAccess.RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId, _logger);

        // Get all friends of the wishlist owner
        var allFriends = await context.Friends
            .AsNoTracking()
            .Include(f => f.FriendUser)
            .Where(f => f.UserId == wishlist.OwnerId && !f.Deleted)
            .Select(f => f.FriendUser)
            .ToListAsync();

        // If the wishlist is private or friends-only, only friends with explicit permissions have access
        if (wishlist.IsPrivate || wishlist.IsFriendsOnly)
        {
            var permittedUserIds = await context.WishlistPermissions
                .Where(wp => wp.WishlistId == wishlist.Id && wp.UserId != null && !wp.Deleted)
                .Select(wp => wp.UserId)
                .ToListAsync();

            var friendsWithPermission = allFriends.Where(f => permittedUserIds.Contains(f.Id)).ToList();
            return friendsWithPermission.Select(friend => friend.ToModel()!).ToList();
        }

        // If the wishlist is public to friends, all friends have access
        return allFriends.Select(friend => friend.ToModel()!).ToList();
    }
}