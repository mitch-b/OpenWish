using Microsoft.EntityFrameworkCore;
using OpenWish.Application.Converters;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services;

public class ActivityService(IDbContextFactory<ApplicationDbContext> contextFactory) : IActivityService
{
    private const int MaxPageSize = 100;
    private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = contextFactory;

    public async Task<ActivityLogModel> LogActivityAsync(
        string userId,
        string activityType,
        string description,
        int? wishlistId = null,
        int? wishlistItemId = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var activityLog = new ActivityLog
        {
            UserId = userId,
            ActivityType = activityType,
            Description = description,
            WishlistId = wishlistId,
            WishlistItemId = wishlistItemId,
            CreatedOn = DateTimeOffset.UtcNow,
            UpdatedOn = DateTimeOffset.UtcNow
        };

        context.ActivityLogs.Add(activityLog);
        await context.SaveChangesAsync();

        return activityLog.ToModel();
    }

    public async Task<IEnumerable<ActivityLogModel>> GetUserActivityFeedAsync(string userId, int count = 20, int skip = 0)
    {
        (count, skip) = ClampPage(count, skip);
        await using var context = await _contextFactory.CreateDbContextAsync();
        var friendIds = await context.Friends
            .Where(f => f.UserId == userId && !f.Deleted)
            .Select(f => f.FriendUserId)
            .ToListAsync();
        var accessibleWishlistIds = AccessibleWishlistIds(context, userId, friendIds);
        var activities = await context.ActivityLogs
            .Where(a => a.UserId == userId && !a.Deleted &&
                (!a.WishlistId.HasValue ||
                 (a.Wishlist != null && !a.Wishlist.Deleted) ||
                 a.ActivityType == "WishlistDeleted") &&
                (!a.WishlistItemId.HasValue ||
                 (a.WishlistItem != null &&
                  (!a.WishlistItem.Deleted || a.ActivityType == "ItemRemoved") &&
                  a.WishlistItem.Wishlist != null &&
                  accessibleWishlistIds.Contains(a.WishlistItem.WishlistId) &&
                  (!a.WishlistItem.IsPrivate || a.WishlistItem.Wishlist.OwnerId == userId) &&
                  (a.WishlistItem.ReceivedOn == null && a.WishlistItem.ArchivedOn == null ||
                   a.WishlistItem.Wishlist.OwnerId == userId) &&
                  (!a.WishlistItem.IsHiddenFromOwner || a.WishlistItem.Wishlist.OwnerId != userId))))
            .OrderByDescending(a => a.CreatedOn)
            .Skip(skip)
            .Take(count)
            .Include(a => a.User)
            .Include(a => a.Wishlist)
            .Include(a => a.WishlistItem)
            .ToListAsync();

        return RemoveUserEmails(activities.Select(entity => entity.ToModel()).ToList());
    }

    public async Task<IEnumerable<ActivityLogModel>> GetFriendsActivityFeedAsync(string userId, int count = 20, int skip = 0)
    {
        (count, skip) = ClampPage(count, skip);
        await using var context = await _contextFactory.CreateDbContextAsync();
        // Get list of friends
        var friendIds = await context.Friends
            .Where(f => f.UserId == userId && !f.Deleted)
            .Select(f => f.FriendUserId)
            .ToListAsync();

        var accessibleWishlistIds = AccessibleWishlistIds(context, userId, friendIds);

        var activities = await context.ActivityLogs
            .Where(a =>
                !a.Deleted &&
                friendIds.Contains(a.UserId) &&
                (!a.WishlistId.HasValue || (a.Wishlist != null && !a.Wishlist.Deleted)) &&
                (!a.WishlistItemId.HasValue ||
                 (a.WishlistItem != null && !a.WishlistItem.Deleted && a.WishlistItem.WishlistId == a.WishlistId)) &&
                (!a.WishlistId.HasValue || accessibleWishlistIds.Contains(a.WishlistId.Value)) &&
                (!a.WishlistItemId.HasValue ||
                 (a.WishlistItem != null &&
                  (!a.WishlistItem.IsPrivate || a.Wishlist!.OwnerId == userId) &&
                  (a.WishlistItem.ReceivedOn == null && a.WishlistItem.ArchivedOn == null || a.Wishlist!.OwnerId == userId) &&
                  (!a.WishlistItem.IsHiddenFromOwner || a.Wishlist!.OwnerId != userId))) &&
                ((a.ActivityType != "ItemReserved" && a.ActivityType != "ReservationCanceled") ||
                 (a.Wishlist!.OwnerId != userId &&
                  !context.ItemReservations.Any(reservation =>
                      reservation.WishlistItemId == a.WishlistItemId &&
                      reservation.UserId == a.UserId &&
                      reservation.IsAnonymous))))
            .OrderByDescending(a => a.CreatedOn)
            .Skip(skip)
            .Take(count)
            .Include(a => a.User)
            .Include(a => a.Wishlist)
            .Include(a => a.WishlistItem)
            .ToListAsync();

        return RemoveUserEmails(activities.Select(entity => entity.ToModel()).ToList());
    }

    // Mirrors WishlistService access rules so activity never reveals lists the viewer can no longer open.
    private static IQueryable<int> AccessibleWishlistIds(ApplicationDbContext context, string userId, List<string> friendIds) =>
        context.Wishlists
            .Where(w => !w.Deleted && (!w.IsArchived || w.OwnerId == userId) &&
                (w.OwnerId == userId ||
                 context.WishlistPermissions.Any(permission =>
                     permission.WishlistId == w.Id &&
                     permission.UserId == userId &&
                     !permission.Deleted) ||
                 (!w.IsPrivate &&
                  !w.IsFriendsOnly &&
                  friendIds.Contains(w.OwnerId)) ||
                 (!w.IsPrivate &&
                  w.EventId.HasValue &&
                  !w.Event.Deleted &&
                  (w.Event.CreatedBy.Id == userId ||
                   w.Event.EventUsers.Any(eventUser =>
                       eventUser.UserId == userId &&
                       eventUser.Status == "Accepted" &&
                       !eventUser.Deleted)))))
            .Select(w => w.Id);

    public async Task<IEnumerable<ActivityLogModel>> GetWishlistActivityAsync(
        int wishlistId,
        string requestingUserId,
        int count = 20,
        int skip = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingUserId);
        (count, skip) = ClampPage(count, skip);

        await using var context = await _contextFactory.CreateDbContextAsync();
        if (!await WishlistService.CanUserAccessWishlistInternalAsync(context, wishlistId, requestingUserId))
        {
            return [];
        }

        var activities = await context.ActivityLogs
            .Where(a =>
                !a.Deleted &&
                a.WishlistId == wishlistId &&
                (!a.WishlistItemId.HasValue ||
                 (a.WishlistItem != null && !a.WishlistItem.Deleted && a.WishlistItem.WishlistId == a.WishlistId)) &&
                (!a.WishlistItemId.HasValue ||
                 (a.WishlistItem != null &&
                  (!a.WishlistItem.IsPrivate || a.Wishlist!.OwnerId == requestingUserId) &&
                  (a.WishlistItem.ReceivedOn == null && a.WishlistItem.ArchivedOn == null || a.Wishlist!.OwnerId == requestingUserId) &&
                  (!a.WishlistItem.IsHiddenFromOwner || a.Wishlist!.OwnerId != requestingUserId))) &&
                ((a.ActivityType != "ItemReserved" && a.ActivityType != "ReservationCanceled") ||
                 (a.Wishlist!.OwnerId != requestingUserId &&
                  (a.UserId == requestingUserId ||
                   !context.ItemReservations.Any(reservation =>
                       reservation.WishlistItemId == a.WishlistItemId &&
                       reservation.UserId == a.UserId &&
                       reservation.IsAnonymous)))))
            .OrderByDescending(a => a.CreatedOn)
            .Skip(skip)
            .Take(count)
            .Include(a => a.User)
            .Include(a => a.WishlistItem)
            .ToListAsync();

        return RemoveUserEmails(activities.Select(entity => entity.ToModel()).ToList());
    }

    private static (int Count, int Skip) ClampPage(int count, int skip) =>
        (Math.Clamp(count, 1, MaxPageSize), Math.Max(skip, 0));

    private static IEnumerable<ActivityLogModel> RemoveUserEmails(IEnumerable<ActivityLogModel> activities)
    {
        var activityModels = activities.ToList();
        foreach (var activity in activityModels)
        {
            if (activity.User is not null)
            {
                activity.User.Email = string.Empty;
            }

            if (activity.Wishlist?.Owner is not null)
            {
                activity.Wishlist.Owner.Email = string.Empty;
            }
        }

        return activityModels;
    }
}