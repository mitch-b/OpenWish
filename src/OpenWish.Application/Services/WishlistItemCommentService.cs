using Microsoft.EntityFrameworkCore;
using OpenWish.Application.Converters;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services;

public class WishlistItemCommentService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IActivityService activityService) : IWishlistItemCommentService
{
    private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = contextFactory;
    private readonly IActivityService _activityService = activityService;

    public async Task<ItemCommentModel> AddCommentToItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string userId, string text)
    {
        var (wishlistId, itemId) = await WishlistAccess.ResolveItemKeysAsync(_contextFactory, wishlistPublicId, itemPublicId);

        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var item = await WishlistAccess.GetWishlistItemForUpdateAsync(context, wishlistId, itemId);
        if (item is null || item.Deleted)
        {
            throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");
        }

        await WishlistAccess.EnsureItemIsVisibleAsync(context, item, userId);
        var comment = new ItemComment
        {
            WishlistItemId = itemId,
            UserId = userId,
            Text = text,
            CreatedOn = DateTimeOffset.UtcNow,
            UpdatedOn = DateTimeOffset.UtcNow
        };

        context.ItemComments.Add(comment);
        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        // Log activity
        await _activityService.LogActivityAsync(
            userId,
            "ItemCommentAdded",
            $"Comment added to item: {item.Name}",
            wishlistId,
            itemId);

        return WishlistAccess.SanitizeComments([comment.ToModel()])[0];
    }

    public async Task<IEnumerable<ItemCommentModel>> GetItemCommentsByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string requestingUserId)
    {
        var (wishlistId, itemId) = await WishlistAccess.ResolveItemKeysAsync(_contextFactory, wishlistPublicId, itemPublicId);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var item = await context.WishlistItems
            .FirstOrDefaultAsync(i => i.Id == itemId && i.WishlistId == wishlistId && !i.Deleted)
            ?? throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");

        await WishlistAccess.EnsureItemIsVisibleAsync(context, item, requestingUserId);
        var comments = await context.ItemComments
            .Include(c => c.User)
            .Where(c => c.WishlistItemId == itemId && !c.Deleted)
            .OrderBy(c => c.CreatedOn)
            .ToListAsync();

        return WishlistAccess.SanitizeComments(comments.Select(entity => entity.ToModel()).ToList());
    }

    public async Task<bool> RemoveItemCommentByPublicIdAsync(string commentPublicId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var comment = await context.ItemComments
            .SingleOrDefaultAsync(c => c.PublicId == commentPublicId && !c.Deleted);

        if (comment == null)
        {
            return false;
        }

        // Only the comment author or the wishlist owner can delete comments
        var isCommentAuthor = comment.UserId == userId;

        if (!isCommentAuthor)
        {
            // Check if user is wishlist owner
            var item = await context.WishlistItems
                .Include(i => i.Wishlist)
                .FirstOrDefaultAsync(i => i.Id == comment.WishlistItemId && !i.Deleted);

            if (item?.Wishlist is not { Deleted: false } wishlist || wishlist.OwnerId != userId ||
                !WishlistAccess.CanViewerSeeItem(item, wishlist.OwnerId, userId))
            {
                return false;
            }
        }

        comment.Deleted = true;
        comment.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return true;
    }
}