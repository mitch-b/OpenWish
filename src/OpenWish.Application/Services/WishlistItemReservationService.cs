using Microsoft.EntityFrameworkCore;
using OpenWish.Application.Converters;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services;

public class WishlistItemReservationService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IActivityService activityService) : IWishlistItemReservationService
{
    private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = contextFactory;
    private readonly IActivityService _activityService = activityService;

    public async Task<bool> ReserveItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string userId, bool isAnonymous = false)
    {
        var (wishlistId, itemId) = await WishlistAccess.ResolveItemKeysAsync(_contextFactory, wishlistPublicId, itemPublicId);

        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var item = await WishlistAccess.GetWishlistItemForUpdateAsync(context, wishlistId, itemId);
        if (item is null || item.Deleted || item.ReceivedOn is not null || item.ArchivedOn is not null)
        {
            throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");
        }

        var wishlist = await WishlistAccess.EnsureItemIsVisibleAsync(context, item, userId);

        if (wishlist.OwnerId == userId)
        {
            throw new UnauthorizedAccessException("Wishlist owners cannot reserve their own gifts.");
        }

        // Check if item is already reserved
        var existingReservation = await context.ItemReservations
            .FirstOrDefaultAsync(r => r.WishlistItemId == itemId && !r.Deleted);

        if (existingReservation != null)
        {
            return false;
        }

        var reservation = new ItemReservation
        {
            WishlistItemId = itemId,
            UserId = userId,
            IsAnonymous = isAnonymous,
            ReservationDate = DateTimeOffset.UtcNow,
            CreatedOn = DateTimeOffset.UtcNow,
            UpdatedOn = DateTimeOffset.UtcNow
        };

        context.ItemReservations.Add(reservation);
        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        // Log activity
        await _activityService.LogActivityAsync(
            userId,
            "ItemReserved",
            $"Reserved item: {item.Name}",
            wishlistId,
            itemId);

        return true;
    }

    public async Task<bool> CancelReservationByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId)
    {
        if (await WishlistAccess.FindItemKeysAsync(_contextFactory, wishlistPublicId, itemPublicId) is not { } keys)
        {
            return false;
        }

        var (wishlistId, itemId) = keys;

        await using var context = await _contextFactory.CreateDbContextAsync();
        // A shopper can release their own claim even after their wishlist access changes.
        var reservation = await context.ItemReservations
            .Include(r => r.WishlistItem)
            .FirstOrDefaultAsync(r => r.WishlistItemId == itemId && r.UserId == userId && !r.Deleted &&
                r.WishlistItem!.WishlistId == wishlistId && !r.WishlistItem.Deleted);

        if (reservation == null)
        {
            return false;
        }

        reservation.Deleted = true;
        reservation.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();

        // Log activity
        await _activityService.LogActivityAsync(
            userId,
            "ReservationCanceled",
            $"Canceled reservation for item: {reservation.WishlistItem!.Name}",
            wishlistId,
            itemId);

        return true;
    }

    public async Task<ItemReservationModel?> GetItemReservationByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string requestingUserId)
    {
        var (wishlistId, itemId) = await WishlistAccess.ResolveItemKeysAsync(_contextFactory, wishlistPublicId, itemPublicId);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var item = await context.WishlistItems
            .Include(i => i.Wishlist)
            .FirstOrDefaultAsync(i => i.Id == itemId && i.WishlistId == wishlistId && !i.Deleted)
            ?? throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");

        var wishlist = await WishlistAccess.EnsureItemIsVisibleAsync(context, item, requestingUserId);
        if (wishlist.OwnerId == requestingUserId)
        {
            return null;
        }

        var reservation = await context.ItemReservations
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.WishlistItemId == itemId && !r.Deleted);

        if (reservation is null)
        {
            return null;
        }

        var model = reservation.ToModel();
        WishlistAccess.SanitizeReservation(model, requestingUserId);
        return model;
    }
}