using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenWish.Application.Converters;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services;

public class WishlistService(IDbContextFactory<ApplicationDbContext> contextFactory, IActivityService activityService, ILogger<WishlistService> logger) : IWishlistService
{
    private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = contextFactory;
    private readonly IActivityService _activityService = activityService;
    private readonly ILogger<WishlistService> _logger = logger;

    public async Task<WishlistModel> CreateWishlistAsync(WishlistModel wishlistModel, string ownerId)
    {
        ArgumentNullException.ThrowIfNull(wishlistModel);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId, nameof(ownerId));
        var name = NormalizeWishlistName(wishlistModel.Name);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlistEntity = wishlistModel.ToEntity(name, ownerId);
        ApplyPublicSharing(wishlistEntity, wishlistModel);

        if (wishlistModel.EventId.HasValue)
        {
            var eventEntity = await context.Events
                .Include(e => e.CreatedBy)
                .Include(e => e.EventUsers)
                .FirstOrDefaultAsync(e => e.Id == wishlistModel.EventId.Value && !e.Deleted)
                ?? throw new KeyNotFoundException($"Event {wishlistModel.EventId.Value} not found");

            if (!WishlistAccess.IsEventMember(eventEntity, ownerId))
            {
                throw new UnauthorizedAccessException("You must be part of the event to create a wishlist for it.");
            }

            wishlistEntity.EventId = wishlistModel.EventId;
        }

        var entry = context.Wishlists.Add(wishlistEntity);
        await context.SaveChangesAsync();

        _logger.LogInformation("Wishlist '{Name}' created by user {UserId}", wishlistEntity.Name, ownerId);

        // Log activity
        await _activityService.LogActivityAsync(
            ownerId,
            "WishlistCreated",
            $"Created wishlist: {wishlistEntity.Name}",
            wishlistEntity.Id);

        var resultModel = entry.Entity.ToModel();
        return resultModel;
    }

    public async Task<WishlistModel> GetWishlistByPublicIdAsync(string publicId, string? userId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicId, nameof(publicId));

        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlistEntity = await context.Wishlists
            .Include(w => w.Items.Where(i => !i.Deleted))
            .Include(w => w.Owner)
            .Include(w => w.Event)
                .ThenInclude(e => e!.CreatedBy)
            .Include(w => w.Event)
                .ThenInclude(e => e!.EventUsers)
            .FirstOrDefaultAsync(w => w.PublicId == publicId && !w.Deleted);

        if (wishlistEntity == null)
        {
            throw new KeyNotFoundException($"Wishlist {publicId} not found");
        }

        // Check authorization if userId is provided
        if (!string.IsNullOrEmpty(userId))
        {
            var canAccess = await WishlistAccess.CanUserAccessWishlistAsync(context, wishlistEntity.Id, userId);
            if (!canAccess)
            {
                _logger.LogWarning("Access denied: user {UserId} attempted to access wishlist {PublicId}", userId, publicId);
                throw new UnauthorizedAccessException($"Access denied to wishlist {publicId}");
            }
        }

        var wishlistModel = wishlistEntity.ToModel();
        AttachEventSummary(wishlistModel, wishlistEntity.Event, userId);
        WishlistAccess.FilterWishlistItemsForViewer(wishlistModel, userId);
        return wishlistModel;
    }

    public async Task<IEnumerable<WishlistModel>> GetUserWishlistsAsync(string userId, bool archived = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlistEntities = await context.Wishlists
            .Where(w => !w.Deleted && w.OwnerId == userId && w.IsArchived == archived)
            .Include(w => w.Items.Where(i => !i.Deleted))
            .Include(w => w.Owner)
            .Include(w => w.Event)
                .ThenInclude(e => e!.CreatedBy)
            .Include(w => w.Event)
                .ThenInclude(e => e!.EventUsers)
            .ToListAsync();

        var wishlistModels = wishlistEntities.Select(entity => entity.ToModel()).ToList();

        for (var index = 0; index < wishlistModels.Count; index++)
        {
            AttachEventSummary(wishlistModels[index], wishlistEntities[index].Event, userId);
            WishlistAccess.FilterWishlistItemsForViewer(wishlistModels[index], userId);
        }

        return wishlistModels;
    }

    public async Task SetWishlistArchivedAsync(string publicId, string userId, bool archived)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == publicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {publicId} not found");

        if (wishlist.OwnerId != userId)
        {
            throw new UnauthorizedAccessException("Only the wishlist owner can archive or restore it.");
        }

        if (wishlist.IsArchived != archived)
        {
            wishlist.IsArchived = archived;
            wishlist.UpdatedOn = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
        }
    }

    public async Task<WishlistModel> UpdateWishlistByPublicIdAsync(
        string publicId,
        WishlistModel wishlistModel,
        string requestorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicId, nameof(publicId));
        ArgumentNullException.ThrowIfNull(wishlistModel);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestorId, nameof(requestorId));
        var name = NormalizeWishlistName(wishlistModel.Name);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var existingWishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == publicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {publicId} not found");

        if (existingWishlist.OwnerId != requestorId)
        {
            throw new UnauthorizedAccessException("Only the wishlist owner can update wishlist settings.");
        }

        wishlistModel.ApplyTo(existingWishlist, name);
        ApplyPublicSharing(existingWishlist, wishlistModel);
        existingWishlist.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();

        // Log activity
        await _activityService.LogActivityAsync(
            existingWishlist.OwnerId,
            "WishlistUpdated",
            $"Updated wishlist: {existingWishlist.Name}",
            existingWishlist.Id);

        var updatedModel = existingWishlist.ToModel();
        return updatedModel;
    }

    public async Task<WishlistPublicLink> GetPublicLinkAsync(string publicId, string ownerId, bool replace = false)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = replace && context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var wishlist = await WishlistAccess.GetOwnedWishlistAsync(context, publicId, ownerId, lockRow: transaction is not null);
        if (wishlist.IsArchived || wishlist.PublicShareToken is null)
        {
            throw new KeyNotFoundException("This wishlist has no active public link.");
        }

        if (replace)
        {
            wishlist.PublicShareToken = PublicWishlistService.CreateToken();
            wishlist.UpdatedOn = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
            if (transaction is not null)
            {
                await transaction.CommitAsync();
            }
        }

        return new WishlistPublicLink($"/shared/wishlists/{wishlist.PublicShareToken}");
    }

    private static void ApplyPublicSharing(Wishlist wishlist, WishlistModel model)
    {
        if (model.IsPublicByLink)
        {
            wishlist.IsPrivate = false;
            wishlist.IsFriendsOnly = false;
        }

        wishlist.PublicShareToken = model.IsPublicByLink
            ? wishlist.PublicShareToken ?? PublicWishlistService.CreateToken()
            : null;
        wishlist.AllowGuestReservations = model.IsPublicByLink && model.AllowGuestReservations;
        wishlist.AllowGuestPurchases = wishlist.AllowGuestReservations && model.AllowGuestPurchases;
    }

    public async Task DeleteWishlistByPublicIdAsync(string publicId, string requestingUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicId, nameof(publicId));

        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await WishlistAccess.RequireWishlistOwnerAsync(context, publicId, requestingUserId, _logger);

        wishlist.Deleted = true;
        wishlist.UpdatedOn = DateTimeOffset.UtcNow;

        // Log activity
        await _activityService.LogActivityAsync(
            wishlist.OwnerId,
            "WishlistDeleted",
            $"Deleted wishlist: {wishlist.Name}",
            wishlist.Id);

        await context.SaveChangesAsync();
    }

    public async Task<IEnumerable<WishlistModel>> GetEditableWishlistsAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        await using var context = await _contextFactory.CreateDbContextAsync();
        // Applies the WishlistAccess.CanUserEditWishlistAsync rules in one query, so wishlist pickers don't check each list separately.
        var wishlistEntities = await context.Wishlists
            .Where(w => !w.Deleted && !w.IsArchived &&
                (w.OwnerId == userId ||
                 context.WishlistPermissions.Any(wp =>
                     wp.WishlistId == w.Id &&
                     wp.UserId == userId &&
                     !wp.Deleted &&
                     (wp.PermissionType == "Edit" || wp.PermissionType == "Admin")) ||
                 (w.IsCollaborative &&
                  !w.IsPrivate &&
                  w.Event != null &&
                  !w.Event.Deleted &&
                  (w.Event.CreatedBy.Id == userId ||
                   w.Event.EventUsers.Any(eu => !eu.Deleted && eu.Status == "Accepted" && eu.UserId == userId)))))
            .Include(w => w.Owner)
            .Include(w => w.Items.Where(i => !i.Deleted))
            .ToListAsync();

        var wishlistModels = wishlistEntities.Select(entity => entity.ToModel()).ToList();
        foreach (var wishlistModel in wishlistModels)
        {
            WishlistAccess.FilterWishlistItemsForViewer(wishlistModel, userId);
        }

        return wishlistModels;
    }

    public async Task<IEnumerable<WishlistModel>> GetFriendsWishlistsAsync(string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        // Get all friends of the current user
        var friendIds = await context.Friends
            .Where(f => f.UserId == userId && !f.Deleted)
            .Select(f => f.FriendUserId)
            .Union(context.Friends
                .Where(f => f.FriendUserId == userId && !f.Deleted)
                .Select(f => f.UserId))
            .ToListAsync();

        // Get wishlists that the user has explicit permission to access (for friends-only wishlists)
        var permittedWishlistIds = await context.WishlistPermissions
            .Where(wp => wp.UserId == userId && !wp.Deleted)
            .Select(wp => wp.WishlistId)
            .ToListAsync();

        // Get public wishlists (non-private, not friends-only) from friends OR wishlists with explicit permissions
        var wishlists = await context.Wishlists
            .Where(w => !w.Deleted && !w.IsArchived && !w.IsPrivate &&
                ((friendIds.Contains(w.OwnerId) && !w.IsFriendsOnly) ||
                 permittedWishlistIds.Contains(w.Id)))
            .Include(w => w.Owner)
            .Include(w => w.Items.Where(i => !i.Deleted))
            .ToListAsync();

        var friendModels = wishlists.Select(entity => entity.ToModel()).ToList();
        foreach (var model in friendModels)
        {
            WishlistAccess.FilterWishlistItemsForViewer(model, userId);
        }

        return friendModels;
    }

    public async Task<bool> CanUserAccessWishlistByPublicIdAsync(string wishlistPublicId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        return await WishlistAccess.CanUserAccessWishlistAsync(context, wishlist, userId);
    }

    public async Task<bool> CanUserEditWishlistByPublicIdAsync(string wishlistPublicId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        return await WishlistAccess.CanUserEditWishlistAsync(context, wishlist, userId);
    }

    private static void AttachEventSummary(WishlistModel wishlist, Event? eventEntity, string? requestingUserId)
    {
        if (eventEntity is null ||
            string.IsNullOrWhiteSpace(requestingUserId) ||
            !WishlistAccess.IsEventMember(eventEntity, requestingUserId))
        {
            return;
        }

        wishlist.Event = new EventModel
        {
            Name = eventEntity.Name,
            Date = eventEntity.Date,
            PublicId = eventEntity.PublicId,
            CreatedBy = null,
            EventUsers = []
        };
    }

    private static string NormalizeWishlistName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Give the wishlist a name.", nameof(WishlistModel.Name));
        }

        return name.Trim();
    }
}