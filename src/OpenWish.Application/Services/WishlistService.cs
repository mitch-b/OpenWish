using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenWish.Application.Converters;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services;

public class WishlistService(IDbContextFactory<ApplicationDbContext> contextFactory, IActivityService activityService, ILogger<WishlistService> logger, CurrencySettings? currencies = null) : IWishlistService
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

            if (!IsEventMember(eventEntity, ownerId))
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

    public async Task<WishlistModel> GetWishlistAsync(int id, string? userId = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlistEntity = await context.Wishlists
            .Include(w => w.Items.Where(i => !i.Deleted))
            .Include(w => w.Owner)
            .Include(w => w.Event)
                .ThenInclude(e => e!.CreatedBy)
            .Include(w => w.Event)
                .ThenInclude(e => e!.EventUsers)
            .FirstOrDefaultAsync(w => w.Id == id && !w.Deleted);

        if (wishlistEntity == null)
        {
            throw new KeyNotFoundException($"Wishlist {id} not found");
        }

        // Check authorization if userId is provided
        if (!string.IsNullOrEmpty(userId))
        {
            var canAccess = await CanUserAccessWishlistInternalAsync(context, id, userId);
            if (!canAccess)
            {
                throw new UnauthorizedAccessException($"Access denied to wishlist {id}");
            }
        }

        var wishlistModel = wishlistEntity.ToModel();
        AttachEventSummary(wishlistModel, wishlistEntity.Event, userId);
        FilterWishlistItemsForViewer(wishlistModel, userId);
        return wishlistModel;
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
            var canAccess = await CanUserAccessWishlistInternalAsync(context, wishlistEntity.Id, userId);
            if (!canAccess)
            {
                _logger.LogWarning("Access denied: user {UserId} attempted to access wishlist {PublicId}", userId, publicId);
                throw new UnauthorizedAccessException($"Access denied to wishlist {publicId}");
            }
        }

        var wishlistModel = wishlistEntity.ToModel();
        AttachEventSummary(wishlistModel, wishlistEntity.Event, userId);
        FilterWishlistItemsForViewer(wishlistModel, userId);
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
            FilterWishlistItemsForViewer(wishlistModels[index], userId);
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

    public async Task<WishlistModel> UpdateWishlistAsync(int id, WishlistModel wishlistModel)
    {
        ArgumentNullException.ThrowIfNull(wishlistModel);
        var name = NormalizeWishlistName(wishlistModel.Name);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var existingWishlist = await context.Wishlists.FindAsync(id)
            ?? throw new KeyNotFoundException($"Wishlist {id} not found");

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
        var wishlist = await GetOwnedWishlistAsync(context, publicId, ownerId, lockRow: transaction is not null);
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

    public async Task DeleteWishlistAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists.FindAsync(id)
            ?? throw new KeyNotFoundException($"Wishlist {id} not found");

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

    public async Task DeleteWishlistByPublicIdAsync(string publicId, string requestingUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicId, nameof(publicId));

        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistOwnerAsync(context, publicId, requestingUserId);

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

    public async Task<WishlistItemModel> AddItemToWishlistAsync(int wishlistId, WishlistItemModel itemModel)
    {
        ArgumentNullException.ThrowIfNull(itemModel);

        ValidateItemName(itemModel.Name);
        ValidateItemUrls(itemModel);
        var requestedCurrency = string.IsNullOrWhiteSpace(itemModel.PriceCurrency) ? null : itemModel.PriceCurrency.Trim().ToUpperInvariant();
        var creationRequestHash = string.IsNullOrWhiteSpace(itemModel.PublicId)
            ? null
            : CreateItemRequestHash(itemModel, requestedCurrency);
        var replayCurrency = Currencies.Normalize(requestedCurrency) ?? currencies?.DefaultCurrency ?? Currencies.Legacy;
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists.FindAsync(wishlistId)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistId} not found");

        if (!string.IsNullOrWhiteSpace(itemModel.PublicId))
        {
            var existingItem = await context.WishlistItems
                .FirstOrDefaultAsync(item =>
                    item.WishlistId == wishlistId &&
                    item.PublicId == itemModel.PublicId);

            if (existingItem is not null)
            {
                if (existingItem.Deleted ||
                    !string.Equals(existingItem.CreationRequestHash, creationRequestHash, StringComparison.Ordinal))
                {
                    throw new ArgumentException("The item request key is already in use.");
                }

                return CreateItemRetryResult(existingItem, itemModel, replayCurrency);
            }
        }

        var itemEntity = itemModel.ToEntity(wishlistId);
        itemEntity.PriceCurrency = Currencies.Save(itemModel.Price, requestedCurrency, currencies?.DefaultCurrency ?? Currencies.Legacy);
        if (!string.IsNullOrWhiteSpace(itemModel.PublicId))
        {
            itemEntity.PublicId = itemModel.PublicId;
            itemEntity.CreationRequestHash = creationRequestHash;
        }

        itemEntity.CreatedOn = DateTimeOffset.UtcNow;
        itemEntity.UpdatedOn = DateTimeOffset.UtcNow;
        var maxOrderIndex = await context.WishlistItems
            .Where(i => i.WishlistId == wishlistId && !i.Deleted)
            .MaxAsync(i => i.OrderIndex);

        itemEntity.OrderIndex = (maxOrderIndex ?? -1) + 1;

        var entry = context.WishlistItems.Add(itemEntity);
        try
        {
            await context.SaveChangesAsync();
        }
        catch (DbUpdateException) when (!string.IsNullOrWhiteSpace(itemModel.PublicId))
        {
            await using var reconciliationContext = await _contextFactory.CreateDbContextAsync();
            var existingItem = await reconciliationContext.WishlistItems
                .FirstOrDefaultAsync(item =>
                    item.WishlistId == wishlistId &&
                    item.PublicId == itemModel.PublicId);

            if (existingItem is not null &&
                !existingItem.Deleted &&
                string.Equals(existingItem.CreationRequestHash, creationRequestHash, StringComparison.Ordinal))
            {
                return CreateItemRetryResult(existingItem, itemModel, replayCurrency);
            }

            if (existingItem is not null)
            {
                throw new ArgumentException("The item request key is already in use.");
            }

            throw;
        }

        // Log activity
        await _activityService.LogActivityAsync(
            wishlist.OwnerId,
            "ItemAdded",
            $"Added item: {itemEntity.Name} to wishlist {wishlist.Name}",
            wishlistId,
            itemEntity.Id);

        var resultModel = entry.Entity.ToModel();
        return resultModel;
    }

    private static string CreateItemRequestHash(WishlistItemModel item, string? currency)
    {
        var payload = JsonSerializer.Serialize(new
        {
            item.Name,
            item.Description,
            item.Price,
            item.Url,
            item.Image,
            item.WhereToBuy,
            item.Priority,
            item.IsPrivate,
            item.IsHiddenFromOwner
        });

        // Preserve the request hash produced by older clients that did not send a currency.
        if (currency is not null && item.Price.HasValue)
        {
            payload += currency;
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    // A replay echoes what the caller submitted, never the item's current state, which may have become private since.
    private static WishlistItemModel CreateItemRetryResult(WishlistItem savedItem, WishlistItemModel submittedItem, string? submittedCurrency)
    {
        return new WishlistItemModel
        {
            Id = savedItem.Id,
            PublicId = savedItem.PublicId,
            Name = submittedItem.Name,
            Description = submittedItem.Description,
            Price = submittedItem.Price,
            PriceCurrency = submittedItem.Price.HasValue ? submittedCurrency : null,
            Url = submittedItem.Url,
            Image = submittedItem.Image,
            WhereToBuy = submittedItem.WhereToBuy,
            WishlistId = savedItem.WishlistId,
            Priority = submittedItem.Priority,
            IsPrivate = submittedItem.IsPrivate,
            IsHiddenFromOwner = submittedItem.IsHiddenFromOwner,
            OrderIndex = savedItem.OrderIndex,
            CreatedOn = savedItem.CreatedOn,
            UpdatedOn = savedItem.CreatedOn
        };
    }

    public Task<bool> RemoveItemFromWishlistAsync(int wishlistId, int itemId) =>
        RemoveItemFromWishlistAsync(wishlistId, itemId, userId: null);

    private async Task<bool> RemoveItemFromWishlistAsync(int wishlistId, int itemId, string? userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var item = await GetWishlistItemForUpdateAsync(context, wishlistId, itemId);

        if (item == null)
        {
            return false;
        }

        if (userId is not null)
        {
            await EnsureItemCanBeEditedAsync(context, item, userId);
        }

        if (item.Deleted && !context.Database.IsRelational())
        {
            return true;
        }

        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(existingWishlist => existingWishlist.Id == wishlistId);
        var utcNow = DateTimeOffset.UtcNow;

        var deletedCount = await context.WishlistItems
            .Where(i => i.WishlistId == wishlistId && i.Id == itemId && !i.Deleted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.Deleted, _ => true)
                .SetProperty(i => i.UpdatedOn, _ => utcNow));

        // Cascade soft delete to dependents to keep relationships consistent
        await context.ItemReservations
            .Where(r => r.WishlistItemId == itemId && !r.Deleted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.Deleted, _ => true)
                .SetProperty(r => r.UpdatedOn, _ => utcNow));

        await context.ItemComments
            .Where(c => c.WishlistItemId == itemId && !c.Deleted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.Deleted, _ => true)
                .SetProperty(c => c.UpdatedOn, _ => utcNow));

        await context.ItemReactions
            .Where(r => r.WishlistItemId == itemId && !r.Deleted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.Deleted, _ => true)
                .SetProperty(r => r.UpdatedOn, _ => utcNow));

        await context.WillPurchases
            .Where(wp => wp.WishlistItemId == itemId && !wp.Deleted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(wp => wp.Deleted, _ => true)
                .SetProperty(wp => wp.UpdatedOn, _ => utcNow));

        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        if (deletedCount > 0 && wishlist != null)
        {
            await _activityService.LogActivityAsync(
                wishlist.OwnerId,
                "ItemRemoved",
                $"Removed item: {item.Name} from wishlist {wishlist.Name}",
                wishlistId,
                item.Id);
        }

        return true;
    }

    public async Task<WishlistItemModel> GetWishlistItemAsync(int wishlistId, int itemId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var itemEntity = await context.WishlistItems
            .FirstOrDefaultAsync(i => i.WishlistId == wishlistId && i.Id == itemId && !i.Deleted);

        if (itemEntity == null)
        {
            throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");
        }

        var itemModel = itemEntity.ToModel();
        return itemModel;
    }

    public async Task<IEnumerable<WishlistItemModel>> GetWishlistItemsAsync(int wishlistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var query = context.WishlistItems
            .Where(i => i.WishlistId == wishlistId && !i.Deleted)
            .OrderByDescending(i => i.IsPinned)
            .ThenBy(i => i.OrderIndex);

        return await MapWishlistItemsAsync(context, query);
    }

    public Task<WishlistItemModel> UpdateWishlistItemAsync(int wishlistId, int itemId, WishlistItemModel itemModel) =>
        UpdateWishlistItemAsync(wishlistId, itemId, itemModel, userId: null);

    private async Task<WishlistItemModel> UpdateWishlistItemAsync(
        int wishlistId, int itemId, WishlistItemModel itemModel, string? userId)
    {
        ArgumentNullException.ThrowIfNull(itemModel);

        ValidateItemName(itemModel.Name);
        ValidateItemUrls(itemModel);
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var existingItem = await GetWishlistItemForUpdateAsync(context, wishlistId, itemId);
        if (existingItem is null || existingItem.Deleted)
        {
            throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");
        }

        if (userId is not null)
        {
            await EnsureItemCanBeEditedAsync(context, existingItem, userId);
        }

        existingItem.PriceCurrency = Currencies.Save(itemModel.Price, itemModel.PriceCurrency,
            existingItem.Price.HasValue ? Currencies.Stored(existingItem.PriceCurrency) : currencies?.DefaultCurrency ?? Currencies.Legacy);
        itemModel.ApplyTo(existingItem);
        existingItem.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        // Log activity
        var wishlist = await context.Wishlists.FindAsync(wishlistId);
        if (wishlist != null)
        {
            await _activityService.LogActivityAsync(
                wishlist.OwnerId,
                "ItemUpdated",
                $"Updated item: {existingItem.Name} in wishlist {wishlist.Name}",
                wishlistId,
                itemId);
        }

        var updatedModel = existingItem.ToModel();
        return updatedModel;
    }

    // Wishlist sharing and permissions
    public async Task<WishlistPermissionModel> ShareWishlistAsync(int wishlistId, string userId, string permissionType)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists.FindAsync(wishlistId)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistId} not found");

        // Check if permission already exists
        var existingPermission = await context.WishlistPermissions
            .FirstOrDefaultAsync(wp => wp.WishlistId == wishlistId && wp.UserId == userId && wp.CircleId == null && !wp.Deleted);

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
            WishlistId = wishlistId,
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
            wishlistId);

        return newPermission.ToModel();
    }

    public async Task<string> CreateSharingLinkAsync(int wishlistId, string permissionType, TimeSpan? expiration = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists.FindAsync(wishlistId)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistId} not found");

        // Create a unique token
        string token = Guid.NewGuid().ToString("N");

        // Create a wishlist permission with the token
        var permission = new WishlistPermission
        {
            WishlistId = wishlistId,
            PermissionType = permissionType,
            InvitationToken = token,
            ExpirationDate = expiration.HasValue ? DateTimeOffset.UtcNow.Add(expiration.Value) : null,
            CreatedOn = DateTimeOffset.UtcNow,
            UpdatedOn = DateTimeOffset.UtcNow
        };

        context.WishlistPermissions.Add(permission);
        await context.SaveChangesAsync();

        // Log activity
        await _activityService.LogActivityAsync(
            wishlist.OwnerId,
            "SharingLinkCreated",
            $"Created sharing link for wishlist: {wishlist.Name}",
            wishlistId);

        return token;
    }

    public async Task<bool> AcceptSharingLinkAsync(string token, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var permission = await context.WishlistPermissions
            .FirstOrDefaultAsync(wp => wp.InvitationToken == token && !wp.Deleted && !wp.Wishlist.Deleted && !wp.Wishlist.IsArchived);

        if (permission == null)
        {
            return false;
        }

        // Check if token has expired
        if (permission.ExpirationDate.HasValue && permission.ExpirationDate.Value < DateTimeOffset.UtcNow)
        {
            return false;
        }

        // Update the permission with the user ID and clear the token
        permission.UserId = userId;
        permission.InvitationToken = null;
        permission.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();

        // Log activity
        await _activityService.LogActivityAsync(
            userId,
            "SharingLinkAccepted",
            $"Accepted sharing invitation for wishlist",
            permission.WishlistId);

        return true;
    }

    public async Task<IEnumerable<WishlistPermissionModel>> GetWishlistPermissionsAsync(int wishlistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var permissions = await context.WishlistPermissions
            .Include(wp => wp.User)
            .Where(wp => wp.WishlistId == wishlistId && wp.UserId != null && !wp.Deleted)
            .ToListAsync();

        // A person can hold a manual grant and circle grants; list each person once, preferring the manual one.
        var onePerPerson = permissions
            .GroupBy(wp => wp.UserId)
            .Select(group => group.OrderBy(wp => wp.CircleId.HasValue).First())
            .ToList();
        return onePerPerson.Select(entity => entity.ToModel()).ToList();
    }

    public async Task<bool> RemoveWishlistPermissionAsync(int wishlistId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var permission = await context.WishlistPermissions
            .FirstOrDefaultAsync(wp => wp.WishlistId == wishlistId && wp.UserId == userId && wp.CircleId == null && !wp.Deleted);

        if (permission == null)
        {
            return false;
        }

        permission.Deleted = true;
        permission.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<IEnumerable<WishlistModel>> GetSharedWithMeWishlistsAsync(string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlists = await context.WishlistPermissions
            .Where(wp => wp.UserId == userId && !wp.Deleted)
            .Include(wp => wp.Wishlist)
                .ThenInclude(w => w.Owner)
            .Include(wp => wp.Wishlist)
                .ThenInclude(w => w.Items.Where(i => !i.Deleted))
            .Select(wp => wp.Wishlist)
            .Where(w => !w.Deleted && !w.IsArchived)
            .ToListAsync();

        var sharedModels = wishlists.Select(entity => entity.ToModel()).ToList();
        foreach (var model in sharedModels)
        {
            FilterWishlistItemsForViewer(model, userId);
        }

        return sharedModels;
    }

    public async Task<IEnumerable<WishlistModel>> GetEditableWishlistsAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        await using var context = await _contextFactory.CreateDbContextAsync();
        // Applies the CanUserEditWishlistAsync rules in one query, so wishlist pickers don't check each list separately.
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
            FilterWishlistItemsForViewer(wishlistModel, userId);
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
            FilterWishlistItemsForViewer(model, userId);
        }

        return friendModels;
    }

    public async Task<bool> CanUserAccessWishlistAsync(int wishlistId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await CanUserAccessWishlistInternalAsync(context, wishlistId, userId);
    }

    internal static async Task<bool> CanUserAccessWishlistInternalAsync(ApplicationDbContext context, int wishlistId, string userId)
    {
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.Id == wishlistId && !w.Deleted);
        return wishlist is not null && await CanUserAccessWishlistInternalAsync(context, wishlist, userId);
    }

    private static async Task<bool> CanUserAccessWishlistInternalAsync(ApplicationDbContext context, Wishlist wishlist, string userId)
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

    /// <summary>Batch form of <see cref="CanUserAccessWishlistInternalAsync"/> using a fixed number of queries.</summary>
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

    public async Task<bool> CanUserEditWishlistAsync(int wishlistId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.Id == wishlistId && !w.Deleted);
        return wishlist is not null && await CanUserEditWishlistAsync(context, wishlist, userId);
    }

    private static async Task<bool> CanUserEditWishlistAsync(ApplicationDbContext context, Wishlist wishlist, string userId)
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

    // Item comments
    public async Task<ItemCommentModel> AddCommentToItemAsync(int wishlistId, int itemId, string userId, string text)
    {
        // Verify item exists
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var item = await GetWishlistItemForUpdateAsync(context, wishlistId, itemId);
        if (item is null || item.Deleted)
        {
            throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");
        }

        await EnsureItemIsVisibleAsync(context, item, userId);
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

        return SanitizeComments([comment.ToModel()])[0];
    }

    public async Task<IEnumerable<ItemCommentModel>> GetItemCommentsAsync(int wishlistId, int itemId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var item = await context.WishlistItems
            .FirstOrDefaultAsync(i => i.Id == itemId && i.WishlistId == wishlistId && !i.Deleted)
            ?? throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");

        await EnsureItemIsVisibleAsync(context, item, requestingUserId);
        var comments = await context.ItemComments
            .Include(c => c.User)
            .Where(c => c.WishlistItemId == itemId && !c.Deleted)
            .OrderBy(c => c.CreatedOn)
            .ToListAsync();

        return SanitizeComments(comments.Select(entity => entity.ToModel()).ToList());
    }

    public async Task<bool> RemoveItemCommentAsync(int commentId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var comment = await context.ItemComments.FindAsync(commentId);

        if (comment == null || comment.Deleted)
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
                !CanViewerSeeItem(item, wishlist.OwnerId, userId))
            {
                return false;
            }
        }

        comment.Deleted = true;
        comment.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return true;
    }

    // Item reservations
    public async Task<bool> ReserveItemAsync(int wishlistId, int itemId, string userId, bool isAnonymous = false)
    {
        // Verify item exists
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var item = await GetWishlistItemForUpdateAsync(context, wishlistId, itemId);
        if (item is null || item.Deleted || item.ReceivedOn is not null || item.ArchivedOn is not null)
        {
            throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");
        }

        var wishlist = await EnsureItemIsVisibleAsync(context, item, userId);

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

    public async Task<bool> CancelReservationAsync(int wishlistId, int itemId, string userId)
    {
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

    public async Task<ItemReservationModel?> GetItemReservationAsync(int wishlistId, int itemId, string requestingUserId)
    {
        // Verify item exists
        await using var context = await _contextFactory.CreateDbContextAsync();
        var item = await context.WishlistItems
            .Include(i => i.Wishlist)
            .FirstOrDefaultAsync(i => i.Id == itemId && i.WishlistId == wishlistId && !i.Deleted)
            ?? throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");

        var wishlist = await EnsureItemIsVisibleAsync(context, item, requestingUserId);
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
        SanitizeReservation(model, requestingUserId);
        return model;
    }

    public async Task<bool> IsItemReservedAsync(int itemId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.ItemReservations
            .AnyAsync(r => r.WishlistItemId == itemId && !r.Deleted);
    }

    // PublicId-based methods for public routes
    public async Task<IEnumerable<WishlistItemModel>> GetWishlistItemsByPublicIdAsync(string wishlistPublicId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistAccessAsync(context, wishlistPublicId, requestingUserId);

        var query = context.WishlistItems
            .Where(i => i.WishlistId == wishlist.Id && !i.Deleted)
            .OrderByDescending(i => i.IsPinned)
            .ThenBy(i => i.OrderIndex);

        var items = await MapWishlistItemsAsync(context, query, wishlist.OwnerId, requestingUserId);
        return FilterWishlistItemsForViewer(items, wishlist.OwnerId, requestingUserId);
    }

    public async Task<WishlistItemModel> GetWishlistItemByPublicIdAsync(string wishlistPublicId, int itemId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistAccessAsync(context, wishlistPublicId, requestingUserId);

        var itemEntity = await context.WishlistItems
            .FirstOrDefaultAsync(i => i.WishlistId == wishlist.Id && i.Id == itemId && !i.Deleted)
            ?? throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistPublicId}");

        if (!CanViewerSeeItem(itemEntity, wishlist.OwnerId, requestingUserId))
        {
            throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistPublicId}");
        }

        return itemEntity.ToModel();
    }

    public async Task<WishlistItemModel> AddItemToWishlistByPublicIdAsync(
        string wishlistPublicId, WishlistItemModel itemModel, string requestingUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingUserId);
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!await CanUserEditWishlistAsync(context, wishlist, requestingUserId))
        {
            throw new UnauthorizedAccessException("You do not have permission to add ideas to this wishlist.");
        }

        return await AddItemToWishlistAsync(wishlist.Id, itemModel);
    }

    public async Task<bool> RemoveItemFromWishlistByPublicIdAsync(string wishlistPublicId, int itemId, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var keys = await FindItemKeysAsync(wishlistPublicId, item => item.Id == itemId);
        return keys is { } item && await RemoveItemFromWishlistAsync(item.WishlistId, item.ItemId, userId);
    }

    public async Task<WishlistItemModel> UpdateWishlistItemByPublicIdAsync(
        string wishlistPublicId, int itemId, WishlistItemModel item, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var (wishlistId, id) = await ResolveItemKeysAsync(wishlistPublicId, entry => entry.Id == itemId);
        return await UpdateWishlistItemAsync(wishlistId, id, item, userId);
    }

    public async Task<WishlistItemModel> UpdateWishlistItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, WishlistItemModel item, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var (wishlistId, itemId) = await ResolveItemKeysAsync(wishlistPublicId, entry => entry.PublicId == itemPublicId);
        return await UpdateWishlistItemAsync(wishlistId, itemId, item, userId);
    }

    public async Task<WishlistItemModel> ConfirmWishlistItemStillWantedByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!string.Equals(wishlist.OwnerId, requestingUserId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Only the wishlist owner can confirm an idea.");
        }

        var item = await context.WishlistItems
            .FirstOrDefaultAsync(i =>
                i.WishlistId == wishlist.Id &&
                i.PublicId == itemPublicId &&
                !i.Deleted &&
                !i.IsHiddenFromOwner)
            ?? throw new KeyNotFoundException($"Item {itemPublicId} not found in wishlist {wishlistPublicId}");

        item.UpdatedOn = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync();

        return item.ToModel();
    }

    public async Task<WishlistItemModel> SetWishlistItemArchivedByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        bool isArchived,
        string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!string.Equals(wishlist.OwnerId, requestingUserId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Only the wishlist owner can archive an idea.");
        }

        var item = await context.WishlistItems
            .FirstOrDefaultAsync(i =>
                i.WishlistId == wishlist.Id &&
                i.PublicId == itemPublicId &&
                !i.Deleted &&
                !i.IsHiddenFromOwner &&
                i.ReceivedOn == null)
            ?? throw new KeyNotFoundException($"Item {itemPublicId} not found in wishlist {wishlistPublicId}");

        if (isArchived != (item.ArchivedOn is not null))
        {
            var now = DateTimeOffset.UtcNow;
            item.ArchivedOn = isArchived ? now : null;
            item.UpdatedOn = now;
            await context.SaveChangesAsync();
        }

        return item.ToModel();
    }

    public async Task<WishlistItemModel> SetWishlistItemReceivedByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        SetWishlistItemReceivedRequest request,
        string requestingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var thankYou = request.ThankYouMessage?.Trim();
        if (thankYou?.Length > SetWishlistItemReceivedRequest.MaxThankYouLength)
        {
            throw new ArgumentException(
                UiText.Get("Web.ThankYouTooLong", SetWishlistItemReceivedRequest.MaxThankYouLength),
                nameof(request));
        }

        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .Include(w => w.Owner)
            .Include(w => w.Event)
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!string.Equals(wishlist.OwnerId, requestingUserId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Only the wishlist owner can mark an idea as received.");
        }

        var item = await context.WishlistItems
            .FirstOrDefaultAsync(i =>
                i.WishlistId == wishlist.Id &&
                i.PublicId == itemPublicId &&
                !i.Deleted &&
                !i.IsHiddenFromOwner)
            ?? throw new KeyNotFoundException($"Item {itemPublicId} not found in wishlist {wishlistPublicId}");

        var now = DateTimeOffset.UtcNow;
        if (!request.IsReceived)
        {
            if (item.ReceivedOn is not null)
            {
                item.ReceivedOn = null;
                item.UpdatedOn = now;
                await context.SaveChangesAsync();
            }

            return item.ToModel();
        }

        if (item.ReceivedOn is not null)
        {
            return item.ToModel();
        }

        if (item.ArchivedOn is not null)
        {
            throw new KeyNotFoundException($"Item {itemPublicId} not found in wishlist {wishlistPublicId}");
        }

        if (wishlist.Event is { Deleted: false } occasion && occasion.Date > now)
        {
            throw new ArgumentException(
                UiText.Get("Web.CannotMarkReceivedBeforeEvent", occasion.Date.ToString(UiText.Get("Date.LongDate"))),
                nameof(request));
        }

        item.ReceivedOn = now;
        item.UpdatedOn = now;
        await context.SaveChangesAsync();

        if (!string.IsNullOrEmpty(thankYou))
        {
            await DeliverThankYouAsync(context, wishlist, item, thankYou, now);
        }

        return item.ToModel();
    }

    private static async Task DeliverThankYouAsync(
        ApplicationDbContext context,
        Wishlist wishlist,
        WishlistItem item,
        string message,
        DateTimeOffset now)
    {
        var reserverIds = await context.ItemReservations
            .Where(r => !r.Deleted && r.WishlistItemId == item.Id && r.UserId != null)
            .Select(r => r.UserId!)
            .Distinct()
            .ToListAsync();
        if (reserverIds.Count == 0)
        {
            return;
        }

        var ownerName = PublicDisplayName.From(wishlist.Owner?.UserName, "Someone");
        foreach (var reserverId in reserverIds.Where(id => id != wishlist.OwnerId))
        {
            context.Notifications.Add(new Notification
            {
                UserId = reserverId,
                SenderUserId = wishlist.OwnerId,
                Title = "A thank-you for your gift",
                Type = "ThankYou",
                TextData = System.Text.Json.JsonSerializer.Serialize(new NotificationText("ThankYou", ownerName, item.Name, message)),
                Message = $"{ownerName} received \"{item.Name}\" and says: {message}",
                Date = now,
                IsRead = false,
                CreatedOn = now,
                UpdatedOn = now
            });
        }

        await context.SaveChangesAsync();
    }

    public async Task<WishlistItemModel> UpdateWishlistItemPinByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        bool isPinned,
        string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId);

        var item = await context.WishlistItems
            .FirstOrDefaultAsync(i =>
                i.WishlistId == wishlist.Id &&
                i.PublicId == itemPublicId &&
                !i.Deleted &&
                !i.IsHiddenFromOwner)
            ?? throw new KeyNotFoundException($"Item {itemPublicId} not found in wishlist {wishlistPublicId}");

        item.IsPinned = isPinned;
        item.UpdatedOn = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync();

        return item.ToModel();
    }

    public async Task<IEnumerable<WishlistItemModel>> ReorderWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        ReorderWishlistItemsRequest request,
        string requestingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId);

        var activeItems = await context.WishlistItems
            .Where(item => item.WishlistId == wishlist.Id && !item.Deleted)
            .ToListAsync();
        var orderedItemPublicIds = request.OrderedItemPublicIds;
        var ownerVisibleItems = activeItems
            .Where(item => !item.IsHiddenFromOwner && item.ReceivedOn is null && item.ArchivedOn is null)
            .ToList();

        if (orderedItemPublicIds.Count != ownerVisibleItems.Count ||
            orderedItemPublicIds.Distinct().Count() != orderedItemPublicIds.Count ||
            !ownerVisibleItems.Select(item => item.PublicId).ToHashSet().SetEquals(orderedItemPublicIds))
        {
            throw new ArgumentException("The requested order must contain every visible wishlist item exactly once.", nameof(request));
        }

        var requestedItemsById = ownerVisibleItems.ToDictionary(item => item.PublicId);
        var requestedItems = orderedItemPublicIds.Select(itemPublicId => requestedItemsById[itemPublicId]).ToList();
        var existingOrder = activeItems
            .OrderByDescending(item => item.IsPinned)
            .ThenBy(item => item.OrderIndex)
            .ToList();
        var requestedItemQueue = new Queue<WishlistItem>(requestedItems);
        var utcNow = DateTimeOffset.UtcNow;
        for (var index = 0; index < existingOrder.Count; index++)
        {
            var item = existingOrder[index].IsHiddenFromOwner || existingOrder[index].ReceivedOn is not null || existingOrder[index].ArchivedOn is not null
                ? existingOrder[index]
                : requestedItemQueue.Dequeue();
            item.OrderIndex = index;
            item.UpdatedOn = utcNow;
        }

        await context.SaveChangesAsync();
        var reorderedItems = await MapWishlistItemsAsync(
            context,
            context.WishlistItems
                .Where(item => item.WishlistId == wishlist.Id && !item.Deleted)
                .OrderByDescending(item => item.IsPinned)
                .ThenBy(item => item.OrderIndex));
        return FilterWishlistItemsForViewer(reorderedItems, wishlist.OwnerId, wishlist.OwnerId);
    }

    public async Task<WishlistItemBatchResult> TransferWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        TransferWishlistItemsRequest request,
        string requestingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var itemPublicIds = NormalizeBatchItemIds(request.ItemPublicIds);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var source = await GetOwnedWishlistAsync(context, wishlistPublicId, requestingUserId);
        var target = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == request.TargetWishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {request.TargetWishlistPublicId} not found");
        if (!string.Equals(target.OwnerId, requestingUserId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Ideas can only be moved or copied into your own wishlists.");
        }

        if (!request.Copy && target.Id == source.Id)
        {
            throw new ArgumentException("Choose a different wishlist to move ideas into.", nameof(request));
        }

        var items = await GetOwnerVisibleItemsAsync(context, source.Id, itemPublicIds);
        var nextOrderIndex = ((await context.WishlistItems
            .Where(i => i.WishlistId == target.Id && !i.Deleted)
            .MaxAsync(i => i.OrderIndex)) ?? -1) + 1;
        var utcNow = DateTimeOffset.UtcNow;

        foreach (var item in items.OrderBy(i => i.OrderIndex))
        {
            if (request.Copy)
            {
                context.WishlistItems.Add(new WishlistItem
                {
                    Name = target.Id == source.Id ? $"{item.Name} (copy)" : item.Name,
                    Url = item.Url,
                    Image = item.Image,
                    Description = item.Description,
                    Price = item.Price,
                    PriceCurrency = item.PriceCurrency,
                    WhereToBuy = item.WhereToBuy,
                    WishlistId = target.Id,
                    IsPrivate = item.IsPrivate,
                    Priority = item.Priority,
                    OrderIndex = nextOrderIndex++,
                    CreatedOn = utcNow,
                    UpdatedOn = utcNow
                });
            }
            else
            {
                item.WishlistId = target.Id;
                item.IsPinned = false;
                item.OrderIndex = nextOrderIndex++;
                item.UpdatedOn = utcNow;
            }
        }

        if (!request.Copy)
        {
            // Activity about a moved idea must follow it so source-list viewers cannot read it.
            var movedIds = items.Select(i => i.Id).ToList();
            var activities = await context.ActivityLogs
                .Where(a => a.WishlistItemId != null && movedIds.Contains(a.WishlistItemId.Value) && !a.Deleted)
                .ToListAsync();
            foreach (var activity in activities)
            {
                activity.WishlistId = target.Id;
                activity.UpdatedOn = utcNow;
            }
        }

        await context.SaveChangesAsync();
        return new WishlistItemBatchResult { AffectedCount = items.Count, TargetWishlistName = target.Name };
    }

    public async Task<WishlistItemBatchResult> BulkUpdateWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        BulkUpdateWishlistItemsRequest request,
        string requestingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var itemPublicIds = NormalizeBatchItemIds(request.ItemPublicIds);
        if (request.Action == BulkWishlistItemAction.SetPriority && request.Priority is not (null or >= 1 and <= 3))
        {
            throw new ArgumentException("Priority must be 1, 2, or 3.", nameof(request));
        }

        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await GetOwnedWishlistAsync(context, wishlistPublicId, requestingUserId);
        var items = await GetOwnerVisibleItemsAsync(context, wishlist.Id, itemPublicIds);

        if (request.Action == BulkWishlistItemAction.Remove)
        {
            await RemoveItemsAsync(context, wishlist, items);
            return new WishlistItemBatchResult { AffectedCount = items.Count };
        }

        var utcNow = DateTimeOffset.UtcNow;
        foreach (var item in items)
        {
            switch (request.Action)
            {
                case BulkWishlistItemAction.SetPriority:
                    item.Priority = request.Priority;
                    break;
                case BulkWishlistItemAction.MarkMostWanted:
                    item.IsPinned = true;
                    break;
                case BulkWishlistItemAction.ClearMostWanted:
                    item.IsPinned = false;
                    break;
                default:
                    throw new ArgumentException("Unsupported action.", nameof(request));
            }

            item.UpdatedOn = utcNow;
        }

        await context.SaveChangesAsync();
        return new WishlistItemBatchResult { AffectedCount = items.Count };
    }

    private async Task RemoveItemsAsync(ApplicationDbContext context, Wishlist wishlist, List<WishlistItem> items)
    {
        var itemIds = items.Select(i => i.Id).ToList();
        var utcNow = DateTimeOffset.UtcNow;
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;

        await context.WishlistItems.Where(i => itemIds.Contains(i.Id) && !i.Deleted)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Deleted, _ => true).SetProperty(i => i.UpdatedOn, _ => utcNow));
        await context.ItemReservations.Where(r => itemIds.Contains(r.WishlistItemId) && !r.Deleted)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Deleted, _ => true).SetProperty(r => r.UpdatedOn, _ => utcNow));
        await context.ItemComments.Where(c => itemIds.Contains(c.WishlistItemId) && !c.Deleted)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Deleted, _ => true).SetProperty(c => c.UpdatedOn, _ => utcNow));
        await context.ItemReactions.Where(r => itemIds.Contains(r.WishlistItemId) && !r.Deleted)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Deleted, _ => true).SetProperty(r => r.UpdatedOn, _ => utcNow));
        await context.WillPurchases.Where(wp => itemIds.Contains(wp.WishlistItemId) && !wp.Deleted)
            .ExecuteUpdateAsync(s => s.SetProperty(wp => wp.Deleted, _ => true).SetProperty(wp => wp.UpdatedOn, _ => utcNow));

        foreach (var item in items)
        {
            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = wishlist.OwnerId,
                ActivityType = "ItemRemoved",
                Description = $"Removed item: {item.Name} from wishlist {wishlist.Name}",
                WishlistId = wishlist.Id,
                WishlistItemId = item.Id,
                CreatedOn = utcNow,
                UpdatedOn = utcNow
            });
        }

        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }
    }

    private static List<string> NormalizeBatchItemIds(IEnumerable<string> itemPublicIds)
    {
        var ids = itemPublicIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (ids.Count == 0)
        {
            throw new ArgumentException("Select at least one idea.");
        }

        if (ids.Count > 100)
        {
            throw new ArgumentException("Select no more than 100 ideas at a time.");
        }

        return ids;
    }

    private static async Task<Wishlist> GetOwnedWishlistAsync(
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

    private static async Task<List<WishlistItem>> GetOwnerVisibleItemsAsync(
        ApplicationDbContext context,
        int wishlistId,
        List<string> itemPublicIds)
    {
        var items = await context.WishlistItems
            .Where(i => i.WishlistId == wishlistId &&
                        !i.Deleted &&
                        !i.IsHiddenFromOwner &&
                        i.ReceivedOn == null &&
                        i.ArchivedOn == null &&
                        itemPublicIds.Contains(i.PublicId))
            .ToListAsync();

        if (items.Count != itemPublicIds.Count)
        {
            throw new KeyNotFoundException("One or more selected ideas were not found in this wishlist.");
        }

        return items;
    }

    public async Task<bool> CanUserAccessWishlistByPublicIdAsync(string wishlistPublicId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        return await CanUserAccessWishlistInternalAsync(context, wishlist.Id, userId);
    }

    public async Task<bool> CanUserEditWishlistByPublicIdAsync(string wishlistPublicId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        return await CanUserEditWishlistAsync(wishlist.Id, userId);
    }

    public async Task<WishlistPermissionModel> ShareWishlistByPublicIdAsync(
        string wishlistPublicId, string userId, string permissionType, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId);
        return await ShareWishlistAsync(wishlist.Id, userId, permissionType);
    }

    public async Task<string> CreateSharingLinkByPublicIdAsync(
        string wishlistPublicId, string permissionType, string requestingUserId, TimeSpan? expiration = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId);
        return await CreateSharingLinkAsync(wishlist.Id, permissionType, expiration);
    }

    public async Task<IEnumerable<WishlistPermissionModel>> GetWishlistPermissionsByPublicIdAsync(
        string wishlistPublicId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId);
        return await GetWishlistPermissionsAsync(wishlist.Id);
    }

    public async Task<bool> RemoveWishlistPermissionByPublicIdAsync(
        string wishlistPublicId, string userId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId);
        return await RemoveWishlistPermissionAsync(wishlist.Id, userId);
    }

    // Owner-only management actions; non-owners get the same failure whether or not they can view the list.
    private async Task<Wishlist> RequireWishlistOwnerAsync(
        ApplicationDbContext context, string wishlistPublicId, string requestingUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingUserId);
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!string.Equals(wishlist.OwnerId, requestingUserId, StringComparison.Ordinal))
        {
            _logger.LogWarning("Access denied: user {UserId} attempted to manage wishlist {PublicId}", requestingUserId, wishlistPublicId);
            throw new UnauthorizedAccessException("Only the wishlist owner can manage this wishlist.");
        }

        return wishlist;
    }

    private async Task<Wishlist> RequireWishlistAccessAsync(
        ApplicationDbContext context, string wishlistPublicId, string requestingUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingUserId);
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!await CanUserAccessWishlistInternalAsync(context, wishlist, requestingUserId))
        {
            _logger.LogWarning("Access denied: user {UserId} attempted to access wishlist {PublicId}", requestingUserId, wishlistPublicId);
            throw new UnauthorizedAccessException($"Access denied to wishlist {wishlistPublicId}");
        }

        return wishlist;
    }

    public async Task<ItemCommentModel> AddCommentToItemByPublicIdAsync(string wishlistPublicId, int itemId, string userId, string text)
    {
        var (wishlistId, id) = await ResolveItemKeysAsync(wishlistPublicId, item => item.Id == itemId);
        return await AddCommentToItemAsync(wishlistId, id, userId, text);
    }

    public async Task<IEnumerable<ItemCommentModel>> GetItemCommentsByPublicIdAsync(string wishlistPublicId, int itemId, string requestingUserId)
    {
        var (wishlistId, id) = await ResolveItemKeysAsync(wishlistPublicId, item => item.Id == itemId);
        return await GetItemCommentsAsync(wishlistId, id, requestingUserId);
    }

    public async Task<bool> ReserveItemByPublicIdAsync(string wishlistPublicId, int itemId, string userId, bool isAnonymous = false)
    {
        var (wishlistId, id) = await ResolveItemKeysAsync(wishlistPublicId, item => item.Id == itemId);
        return await ReserveItemAsync(wishlistId, id, userId, isAnonymous);
    }

    public async Task<bool> CancelReservationByPublicIdAsync(string wishlistPublicId, int itemId, string userId)
    {
        var keys = await FindItemKeysAsync(wishlistPublicId, item => item.Id == itemId);
        return keys is { } item && await CancelReservationAsync(item.WishlistId, item.ItemId, userId);
    }

    public async Task<ItemReservationModel?> GetItemReservationByPublicIdAsync(
        string wishlistPublicId,
        int itemId,
        string requestingUserId)
    {
        var (wishlistId, id) = await ResolveItemKeysAsync(wishlistPublicId, item => item.Id == itemId);
        return await GetItemReservationAsync(wishlistId, id, requestingUserId);
    }

    public async Task<bool> RemoveItemFromWishlistByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var (wishlistId, itemId) = await ResolveItemKeysAsync(wishlistPublicId, item => item.PublicId == itemPublicId);
        return await RemoveItemFromWishlistAsync(wishlistId, itemId, userId);
    }

    public async Task<ItemCommentModel> AddCommentToItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string userId, string text)
    {
        var (wishlistId, itemId) = await ResolveItemKeysAsync(wishlistPublicId, item => item.PublicId == itemPublicId);
        return await AddCommentToItemAsync(wishlistId, itemId, userId, text);
    }

    public async Task<IEnumerable<ItemCommentModel>> GetItemCommentsByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string requestingUserId)
    {
        var (wishlistId, itemId) = await ResolveItemKeysAsync(wishlistPublicId, item => item.PublicId == itemPublicId);
        return await GetItemCommentsAsync(wishlistId, itemId, requestingUserId);
    }

    public async Task<bool> RemoveItemCommentByPublicIdAsync(string commentPublicId, string userId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var commentId = await context.ItemComments
            .Where(c => c.PublicId == commentPublicId && !c.Deleted)
            .Select(c => (int?)c.Id)
            .SingleOrDefaultAsync();

        return commentId.HasValue && await RemoveItemCommentAsync(commentId.Value, userId);
    }

    public async Task<bool> ReserveItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string userId, bool isAnonymous = false)
    {
        var (wishlistId, itemId) = await ResolveItemKeysAsync(wishlistPublicId, item => item.PublicId == itemPublicId);
        return await ReserveItemAsync(wishlistId, itemId, userId, isAnonymous);
    }

    public async Task<bool> CancelReservationByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId)
    {
        var keys = await FindItemKeysAsync(wishlistPublicId, item => item.PublicId == itemPublicId);
        return keys is { } item && await CancelReservationAsync(item.WishlistId, item.ItemId, userId);
    }

    public async Task<ItemReservationModel?> GetItemReservationByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string requestingUserId)
    {
        var (wishlistId, itemId) = await ResolveItemKeysAsync(wishlistPublicId, item => item.PublicId == itemPublicId);
        return await GetItemReservationAsync(wishlistId, itemId, requestingUserId);
    }

    private async Task<(int WishlistId, int ItemId)> ResolveItemKeysAsync(
        string wishlistPublicId, Expression<Func<WishlistItem, bool>> matchItem) =>
        await FindItemKeysAsync(wishlistPublicId, matchItem)
            ?? throw new KeyNotFoundException($"Item not found in wishlist {wishlistPublicId}");

    private async Task<(int WishlistId, int ItemId)?> FindItemKeysAsync(
        string wishlistPublicId, Expression<Func<WishlistItem, bool>> matchItem)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var keys = await context.WishlistItems
            .AsNoTracking()
            .Where(matchItem)
            .Where(item => item.Wishlist!.PublicId == wishlistPublicId && !item.Wishlist.Deleted)
            .Select(item => new { item.WishlistId, item.Id })
            .SingleOrDefaultAsync();

        return keys is null ? null : (keys.WishlistId, keys.Id);
    }

    private static async Task<Wishlist> EnsureItemIsVisibleAsync(
        ApplicationDbContext context, WishlistItem item, string viewerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewerId);
        var wishlist = item.Wishlist ?? await context.Wishlists.FindAsync(item.WishlistId);
        if (wishlist is null || wishlist.Deleted || !CanViewerSeeItem(item, wishlist.OwnerId, viewerId) ||
            !await CanUserAccessWishlistInternalAsync(context, wishlist, viewerId))
        {
            throw new KeyNotFoundException($"Item {item.Id} not found in wishlist {item.WishlistId}");
        }

        return wishlist;
    }

    private static async Task EnsureItemCanBeEditedAsync(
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

    public async Task<IEnumerable<ApplicationUserModel>> GetFriendsWithAccessAsync(int wishlistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.Id == wishlistId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistId} not found");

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
                .Where(wp => wp.WishlistId == wishlistId && wp.UserId != null && !wp.Deleted)
                .Select(wp => wp.UserId)
                .ToListAsync();

            var friendsWithPermission = allFriends.Where(f => permittedUserIds.Contains(f.Id)).ToList();
            return friendsWithPermission.Select(friend => friend.ToModel()!).ToList();
        }

        // If the wishlist is public to friends, all friends have access
        return allFriends.Select(friend => friend.ToModel()!).ToList();
    }

    public async Task<IEnumerable<ApplicationUserModel>> GetFriendsWithAccessByPublicIdAsync(
        string wishlistPublicId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId);

        return await GetFriendsWithAccessAsync(wishlist.Id);
    }

    private async Task<List<WishlistItemModel>> MapWishlistItemsAsync(
        ApplicationDbContext context,
        IQueryable<WishlistItem> query,
        string? ownerId = null,
        string? requestingUserId = null)
    {
        var itemEntities = await query.ToListAsync();
        if (itemEntities.Count == 0)
        {
            return [];
        }

        var itemModels = itemEntities.Select(entity => entity.ToModel()).ToList();
        var itemIds = itemEntities.Select(i => i.Id).ToList();

        // Comment counts, badges and the "commented" filter read item.Comments, so load them with the items.
        var commentEntities = await context.ItemComments
            .AsNoTracking()
            .Include(c => c.User)
            .Where(c => !c.Deleted && itemIds.Contains(c.WishlistItemId))
            .OrderBy(c => c.CreatedOn)
            .ToListAsync();
        var commentsByItem = commentEntities
            .GroupBy(c => c.WishlistItemId)
            .ToDictionary(g => g.Key, g => SanitizeComments(g.Select(comment => comment.ToModel()).ToList()));
        foreach (var item in itemModels)
        {
            item.Comments = commentsByItem.TryGetValue(item.Id, out var comments) ? comments : [];
        }

        var reservationEntities = await context.ItemReservations
            .AsNoTracking()
            .Include(r => r.User)
            .Where(r => !r.Deleted && itemIds.Contains(r.WishlistItemId))
            .ToListAsync();

        if (reservationEntities.Count == 0)
        {
            return itemModels;
        }

        var reservationsByItem = reservationEntities
            .GroupBy(r => r.WishlistItemId)
            .ToDictionary(
                g => g.Key,
                g => (ICollection<ItemReservationModel>)g.Select(reservation => reservation.ToModel()).ToList(),
                EqualityComparer<int>.Default);

        foreach (var item in itemModels)
        {
            if (reservationsByItem.TryGetValue(item.Id, out var reservations))
            {
                item.Reservations = reservations;
                if (string.IsNullOrEmpty(requestingUserId) || requestingUserId == ownerId)
                {
                    item.Reservations = [];
                }
                else if (!string.IsNullOrEmpty(requestingUserId))
                {
                    foreach (var reservation in item.Reservations)
                    {
                        SanitizeReservation(reservation, requestingUserId);
                    }
                }
            }
            else if (item.Reservations.Count > 0)
            {
                item.Reservations = [];
            }
        }

        return itemModels;
    }

    private static List<ItemCommentModel> SanitizeComments(List<ItemCommentModel> comments)
    {
        foreach (var comment in comments.Where(c => c.User is not null))
        {
            comment.User!.Email = string.Empty;
            // Sign-up stores the email as the username, so it must not leak through the author name either.
            comment.User.UserName = PublicDisplayName.From(comment.User.UserName, "OpenWish member");
        }

        return comments;
    }

    private static void SanitizeReservation(ItemReservationModel reservation, string requestingUserId)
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

    private static void AttachEventSummary(WishlistModel wishlist, Event? eventEntity, string? requestingUserId)
    {
        if (eventEntity is null ||
            string.IsNullOrWhiteSpace(requestingUserId) ||
            !IsEventMember(eventEntity, requestingUserId))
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

    private static void ValidateItemUrls(WishlistItemModel item)
    {
        ValidateExternalUrl(item.Url, nameof(item.Url));
        ValidateExternalUrl(item.Image, nameof(item.Image));
    }

    private static string NormalizeWishlistName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Give the wishlist a name.", nameof(WishlistModel.Name));
        }

        return name.Trim();
    }

    private static void ValidateItemName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Give the idea a name.", nameof(WishlistItemModel.Name));
        }
    }

    private static void ValidateExternalUrl(string? value, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only absolute HTTP and HTTPS URLs are supported.", propertyName);
        }
    }

    private static void FilterWishlistItemsForViewer(WishlistModel wishlist, string? requestingUserId)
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

    private static IEnumerable<WishlistItemModel> FilterWishlistItemsForViewer(IEnumerable<WishlistItemModel> items, string? ownerId, string? requestingUserId)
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

    private static bool CanViewerSeeItem(WishlistItem item, string? ownerId, string? requestingUserId)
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

    private static bool IsEventMember(Event eventEntity, string userId)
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