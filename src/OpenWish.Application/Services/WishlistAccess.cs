using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;

namespace OpenWish.Application.Services;

/// <summary>
/// Shared wishlist authorization, item visibility and row-locking rules used by the wishlist feature services.
/// </summary>
internal static class WishlistAccess
{
    internal static async Task<bool> CanUserAccessWishlistAsync(ApplicationDbContext context, int wishlistId, string userId)
    {
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.Id == wishlistId && !w.Deleted);
        return wishlist is not null && await CanUserAccessWishlistAsync(context, wishlist, userId);
    }

    internal static async Task<bool> CanUserAccessWishlistAsync(ApplicationDbContext context, Wishlist wishlist, string userId)
    {
        if (wishlist.OwnerId == userId)
        {
            return true;
        }

        if (wishlist.IsArchived)
        {
            return false;
        }

        var hasPermission = await context.WishlistPermissions
            .AnyAsync(wp => wp.WishlistId == wishlist.Id && wp.UserId == userId && !wp.Deleted);

        if (hasPermission)
        {
            return true;
        }

        // If wishlist is not private and not friends-only, check if user is a friend
        if (!wishlist.IsPrivate && !wishlist.IsFriendsOnly)
        {
            var isFriend = await context.Friends
                .AnyAsync(f =>
                    ((f.UserId == userId && f.FriendUserId == wishlist.OwnerId) ||
                    (f.UserId == wishlist.OwnerId && f.FriendUserId == userId)) &&
                    !f.Deleted);

            if (isFriend)
            {
                return true;
            }
        }

        // Private lists stay private even when attached to an event; the event only lists shared ones.
        if (!wishlist.IsPrivate && wishlist.EventId.HasValue && await IsEventMemberAsync(context, wishlist.EventId.Value, userId))
        {
            return true;
        }

        return false;
    }

    /// <summary>Batch form of <see cref="CanUserAccessWishlistAsync(ApplicationDbContext, int, string)"/> using a fixed number of queries.</summary>
    internal static async Task<HashSet<int>> GetAccessibleWishlistIdsAsync(
        ApplicationDbContext context, string userId, IReadOnlyCollection<int> wishlistIds)
    {
        if (wishlistIds.Count == 0)
        {
            return [];
        }

        var wishlists = await context.Wishlists
            .AsNoTracking()
            .Where(w => wishlistIds.Contains(w.Id) && !w.Deleted && (!w.IsArchived || w.OwnerId == userId))
            .Select(w => new { w.Id, w.OwnerId, w.IsPrivate, w.IsFriendsOnly, w.EventId })
            .ToListAsync();
        var ids = wishlists.Select(w => w.Id).ToList();
        var ownerIds = wishlists.Select(w => w.OwnerId).Distinct().ToList();
        var eventIds = wishlists.Where(w => w.EventId.HasValue).Select(w => w.EventId!.Value).Distinct().ToList();

        var permitted = (await context.WishlistPermissions
            .AsNoTracking()
            .Where(wp => ids.Contains(wp.WishlistId) && wp.UserId == userId && !wp.Deleted)
            .Select(wp => wp.WishlistId)
            .ToListAsync()).ToHashSet();

        var friendOwners = (await context.Friends
            .AsNoTracking()
            .Where(f => !f.Deleted &&
                ((f.UserId == userId && ownerIds.Contains(f.FriendUserId)) ||
                 (f.FriendUserId == userId && ownerIds.Contains(f.UserId))))
            .Select(f => f.UserId == userId ? f.FriendUserId : f.UserId)
            .ToListAsync()).ToHashSet();

        var memberEvents = (await context.Events
            .AsNoTracking()
            .Where(e => !e.Deleted && eventIds.Contains(e.Id) &&
                (e.CreatedBy.Id == userId ||
                 e.EventUsers.Any(eu => !eu.Deleted && eu.Status == "Accepted" && eu.UserId == userId)))
            .Select(e => e.Id)
            .ToListAsync()).ToHashSet();

        return wishlists
            .Where(w => w.OwnerId == userId ||
                permitted.Contains(w.Id) ||
                (!w.IsPrivate && !w.IsFriendsOnly && friendOwners.Contains(w.OwnerId)) ||
                (!w.IsPrivate && w.EventId.HasValue && memberEvents.Contains(w.EventId.Value)))
            .Select(w => w.Id)
            .ToHashSet();
    }

    internal static async Task<bool> CanUserEditWishlistAsync(ApplicationDbContext context, Wishlist wishlist, string userId)
    {
        if (wishlist.OwnerId == userId)
        {
            return true;
        }

        if (wishlist.IsArchived)
        {
            return false;
        }

        // A private list stays owner-only for event members; explicit permissions still apply below.
        if (wishlist.IsCollaborative && !wishlist.IsPrivate)
        {
            if (wishlist.EventId.HasValue && await IsEventMemberAsync(context, wishlist.EventId.Value, userId))
            {
                return true;
            }

        }

        var hasEditPermission = await context.WishlistPermissions
            .AnyAsync(wp => wp.WishlistId == wishlist.Id && wp.UserId == userId &&
                    (wp.PermissionType == "Edit" || wp.PermissionType == "Admin") &&
                    !wp.Deleted);

        return hasEditPermission;
    }

    // Owner-only management actions; non-owners get the same failure whether or not they can view the list.
    internal static async Task<Wishlist> RequireWishlistOwnerAsync(
        ApplicationDbContext context, string wishlistPublicId, string requestingUserId, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingUserId);
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!string.Equals(wishlist.OwnerId, requestingUserId, StringComparison.Ordinal))
        {
            logger.LogWarning("Access denied: user {UserId} attempted to manage wishlist {PublicId}", requestingUserId, wishlistPublicId);
            throw new UnauthorizedAccessException("Only the wishlist owner can manage this wishlist.");
        }

        return wishlist;
    }

    internal static async Task<Wishlist> RequireWishlistAccessAsync(
        ApplicationDbContext context, string wishlistPublicId, string requestingUserId, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingUserId);
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!await CanUserAccessWishlistAsync(context, wishlist, requestingUserId))
        {
            logger.LogWarning("Access denied: user {UserId} attempted to access wishlist {PublicId}", requestingUserId, wishlistPublicId);
            throw new UnauthorizedAccessException($"Access denied to wishlist {wishlistPublicId}");
        }

        return wishlist;
    }

    internal static async Task<Wishlist> GetOwnedWishlistAsync(
        ApplicationDbContext context,
        string wishlistPublicId,
        string requestingUserId,
        bool lockRow = false)
    {
        var wishlists = lockRow
            ? context.Wishlists.FromSql(
                $"""SELECT * FROM "Wishlists" WHERE "PublicId" = {wishlistPublicId} FOR UPDATE""")
            : context.Wishlists.AsQueryable();
        var wishlist = await wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!string.Equals(wishlist.OwnerId, requestingUserId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Only the wishlist owner can organize its ideas.");
        }

        return wishlist;
    }

    internal static Task<WishlistItem?> GetWishlistItemForUpdateAsync(
        ApplicationDbContext context,
        int wishlistId,
        int itemId)
    {
        if (!context.Database.IsRelational())
        {
            return context.WishlistItems
                .FirstOrDefaultAsync(item => item.WishlistId == wishlistId && item.Id == itemId);
        }

        return context.WishlistItems
            .FromSqlInterpolated(
                $"""
                SELECT *
                FROM "WishlistItems"
                WHERE "WishlistId" = {wishlistId} AND "Id" = {itemId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync();
    }

    internal static async Task<(int WishlistId, int ItemId)> ResolveItemKeysAsync(
        IDbContextFactory<ApplicationDbContext> contextFactory, string wishlistPublicId, string itemPublicId) =>
        await FindItemKeysAsync(contextFactory, wishlistPublicId, itemPublicId)
            ?? throw new KeyNotFoundException($"Item not found in wishlist {wishlistPublicId}");

    internal static async Task<(int WishlistId, int ItemId)?> FindItemKeysAsync(
        IDbContextFactory<ApplicationDbContext> contextFactory, string wishlistPublicId, string itemPublicId)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var keys = await context.WishlistItems
            .AsNoTracking()
            .Where(item => item.PublicId == itemPublicId)
            .Where(item => item.Wishlist!.PublicId == wishlistPublicId && !item.Wishlist.Deleted)
            .Select(item => new { item.WishlistId, item.Id })
            .SingleOrDefaultAsync();

        return keys is null ? null : (keys.WishlistId, keys.Id);
    }

    internal static async Task<Wishlist> EnsureItemIsVisibleAsync(
        ApplicationDbContext context, WishlistItem item, string viewerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewerId);
        var wishlist = item.Wishlist ?? await context.Wishlists.FindAsync(item.WishlistId);
        if (wishlist is null || wishlist.Deleted || !CanViewerSeeItem(item, wishlist.OwnerId, viewerId) ||
            !await CanUserAccessWishlistAsync(context, wishlist, viewerId))
        {
            throw new KeyNotFoundException($"Item {item.Id} not found in wishlist {item.WishlistId}");
        }

        return wishlist;
    }

    internal static async Task EnsureItemCanBeEditedAsync(
        ApplicationDbContext context, WishlistItem item, string userId)
    {
        var wishlist = await context.Wishlists.FindAsync(item.WishlistId);
        if (wishlist is null || wishlist.Deleted || !await CanUserEditWishlistAsync(context, wishlist, userId))
        {
            throw new UnauthorizedAccessException("You no longer have permission to edit this wishlist.");
        }

        if (!CanViewerSeeItem(item, wishlist.OwnerId, userId))
        {
            throw new KeyNotFoundException($"Item {item.Id} not found in wishlist {item.WishlistId}");
        }
    }

    internal static List<ItemCommentModel> SanitizeComments(List<ItemCommentModel> comments)
    {
        foreach (var comment in comments.Where(c => c.User is not null))
        {
            comment.User!.Email = string.Empty;
            // Sign-up stores the email as the username, so it must not leak through the author name either.
            comment.User.UserName = PublicDisplayName.From(comment.User.UserName, "OpenWish member");
        }

        return comments;
    }

    internal static void SanitizeReservation(ItemReservationModel reservation, string requestingUserId)
    {
        if (reservation.User is not null)
        {
            reservation.User.Email = string.Empty;
        }

        if (reservation.IsAnonymous && reservation.UserId != requestingUserId)
        {
            reservation.UserId = string.Empty;
            reservation.User = null;
        }
    }

    internal static void FilterWishlistItemsForViewer(WishlistModel wishlist, string? requestingUserId)
    {
        if (wishlist.Items is null || wishlist.Items.Count == 0)
        {
            return;
        }

        SeparateReceivedItems(wishlist, requestingUserId);
        if (string.IsNullOrEmpty(requestingUserId) || wishlist.Items.Count == 0)
        {
            return;
        }

        var filteredItems = FilterWishlistItemsForViewer(wishlist.Items, wishlist.OwnerId, requestingUserId).ToList();

        if (filteredItems.Count != wishlist.Items.Count)
        {
            wishlist.Items = filteredItems;
        }
    }

    // Received ideas leave the active list for everyone; only the owner gets them back, in a separate collection.
    private static void SeparateReceivedItems(WishlistModel wishlist, string? requestingUserId)
    {
        var received = wishlist.Items.Where(item => item.ReceivedOn is not null).ToList();
        var archived = wishlist.Items.Where(item => item.ReceivedOn is null && item.ArchivedOn is not null).ToList();
        if (received.Count == 0 && archived.Count == 0)
        {
            return;
        }

        wishlist.Items = wishlist.Items.Where(item => item.ReceivedOn is null && item.ArchivedOn is null).ToList();
        var isOwner = !string.IsNullOrEmpty(requestingUserId) &&
                      string.Equals(wishlist.OwnerId, requestingUserId, StringComparison.Ordinal);
        if (isOwner)
        {
            wishlist.ReceivedItems = received
                .Where(item => !item.IsHiddenFromOwner)
                .OrderByDescending(item => item.ReceivedOn)
                .ToList();
            wishlist.ArchivedItems = archived
                .Where(item => !item.IsHiddenFromOwner)
                .OrderByDescending(item => item.ArchivedOn)
                .ToList();
        }
    }

    internal static IEnumerable<WishlistItemModel> FilterWishlistItemsForViewer(IEnumerable<WishlistItemModel> items, string? ownerId, string? requestingUserId)
    {
        items = items.Where(item => item.ReceivedOn is null && item.ArchivedOn is null);
        if (string.IsNullOrEmpty(requestingUserId))
        {
            return items;
        }

        var itemList = items as ICollection<WishlistItemModel> ?? items.ToList();
        if (itemList.Count == 0)
        {
            return itemList;
        }

        var isOwner = !string.IsNullOrEmpty(ownerId) &&
                      !string.IsNullOrEmpty(requestingUserId) &&
                      string.Equals(ownerId, requestingUserId, StringComparison.Ordinal);

        return itemList.Where(item => ShouldExposeItem(isOwner, item.IsPrivate, item.IsHiddenFromOwner)).ToList();
    }

    internal static bool CanViewerSeeItem(WishlistItem item, string? ownerId, string? requestingUserId)
    {
        var isOwner = !string.IsNullOrEmpty(ownerId) &&
                      !string.IsNullOrEmpty(requestingUserId) &&
                      string.Equals(ownerId, requestingUserId, StringComparison.Ordinal);
        if ((item.ReceivedOn is not null || item.ArchivedOn is not null) && !isOwner)
        {
            return false;
        }

        if (string.IsNullOrEmpty(requestingUserId))
        {
            return true;
        }

        return ShouldExposeItem(isOwner, item.IsPrivate, item.IsHiddenFromOwner);
    }

    private static bool ShouldExposeItem(bool isOwner, bool isPrivate, bool isHiddenFromOwner)
    {
        if (isPrivate && !isOwner)
        {
            return false;
        }

        if (isHiddenFromOwner && isOwner)
        {
            return false;
        }

        return true;
    }

    internal static bool IsEventMember(Event eventEntity, string userId)
    {
        if (string.Equals(eventEntity.CreatedBy?.Id, userId, StringComparison.Ordinal))
        {
            return true;
        }

        return eventEntity.EventUsers.Any(eu =>
            !eu.Deleted &&
            eu.Status == "Accepted" &&
            string.Equals(eu.UserId, userId, StringComparison.Ordinal));
    }

    private static async Task<bool> IsEventMemberAsync(ApplicationDbContext context, int eventId, string userId)
    {
        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted);

        return eventEntity != null && IsEventMember(eventEntity, userId);
    }
}