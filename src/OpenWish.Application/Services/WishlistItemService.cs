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

public class WishlistItemService(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IActivityService activityService,
    ILogger<WishlistItemService> logger,
    CurrencySettings? currencies = null) : IWishlistItemService
{
    private readonly IDbContextFactory<ApplicationDbContext> _contextFactory = contextFactory;
    private readonly IActivityService _activityService = activityService;
    private readonly ILogger<WishlistItemService> _logger = logger;

    public async Task<IEnumerable<WishlistItemModel>> GetWishlistItemsByPublicIdAsync(string wishlistPublicId, string requestingUserId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await WishlistAccess.RequireWishlistAccessAsync(context, wishlistPublicId, requestingUserId, _logger);

        var query = context.WishlistItems
            .Where(i => i.WishlistId == wishlist.Id && !i.Deleted)
            .OrderByDescending(i => i.IsPinned)
            .ThenBy(i => i.OrderIndex);

        var items = await MapWishlistItemsAsync(context, query, wishlist.OwnerId, requestingUserId);
        return WishlistAccess.FilterWishlistItemsForViewer(items, wishlist.OwnerId, requestingUserId);
    }

    public async Task<WishlistItemModel> AddItemToWishlistByPublicIdAsync(
        string wishlistPublicId, WishlistItemModel itemModel, string requestingUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingUserId);
        await using var context = await _contextFactory.CreateDbContextAsync();
        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistPublicId} not found");

        if (!await WishlistAccess.CanUserEditWishlistAsync(context, wishlist, requestingUserId))
        {
            throw new UnauthorizedAccessException("You do not have permission to add ideas to this wishlist.");
        }

        return await AddItemAsync(wishlist, itemModel);
    }

    private async Task<WishlistItemModel> AddItemAsync(Wishlist wishlist, WishlistItemModel itemModel)
    {
        ArgumentNullException.ThrowIfNull(itemModel);

        ValidateItemName(itemModel.Name);
        ValidateItemUrls(itemModel);
        var requestedCurrency = string.IsNullOrWhiteSpace(itemModel.PriceCurrency) ? null : itemModel.PriceCurrency.Trim().ToUpperInvariant();
        var creationRequestHash = string.IsNullOrWhiteSpace(itemModel.PublicId)
            ? null
            : CreateItemRequestHash(itemModel, requestedCurrency);
        var replayCurrency = Currencies.Normalize(requestedCurrency) ?? currencies?.DefaultCurrency ?? Currencies.Legacy;
        var wishlistId = wishlist.Id;
        await using var context = await _contextFactory.CreateDbContextAsync();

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

    public async Task<bool> RemoveItemFromWishlistByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var (wishlistId, itemId) = await WishlistAccess.ResolveItemKeysAsync(_contextFactory, wishlistPublicId, itemPublicId);
        return await RemoveItemAsync(_contextFactory, _activityService, wishlistId, itemId, userId);
    }

    // Connected apps pass no user: they are already scoped to the ideas they added and reuse this cascade.
    internal static async Task<bool> RemoveItemAsync(
        IDbContextFactory<ApplicationDbContext> contextFactory,
        IActivityService activityService,
        int wishlistId,
        int itemId,
        string? userId)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var item = await WishlistAccess.GetWishlistItemForUpdateAsync(context, wishlistId, itemId);

        if (item == null)
        {
            return false;
        }

        if (userId is not null)
        {
            await WishlistAccess.EnsureItemCanBeEditedAsync(context, item, userId);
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
            await activityService.LogActivityAsync(
                wishlist.OwnerId,
                "ItemRemoved",
                $"Removed item: {item.Name} from wishlist {wishlist.Name}",
                wishlistId,
                item.Id);
        }

        return true;
    }

    public async Task<WishlistItemModel> UpdateWishlistItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, WishlistItemModel itemModel, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var (wishlistId, itemId) = await WishlistAccess.ResolveItemKeysAsync(_contextFactory, wishlistPublicId, itemPublicId);
        ArgumentNullException.ThrowIfNull(itemModel);

        ValidateItemName(itemModel.Name);
        ValidateItemUrls(itemModel);
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var existingItem = await WishlistAccess.GetWishlistItemForUpdateAsync(context, wishlistId, itemId);
        if (existingItem is null || existingItem.Deleted)
        {
            throw new KeyNotFoundException($"Item {itemId} not found in wishlist {wishlistId}");
        }

        await WishlistAccess.EnsureItemCanBeEditedAsync(context, existingItem, userId);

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
        var wishlist = await WishlistAccess.RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId, _logger);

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
        var wishlist = await WishlistAccess.RequireWishlistOwnerAsync(context, wishlistPublicId, requestingUserId, _logger);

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
        return WishlistAccess.FilterWishlistItemsForViewer(reorderedItems, wishlist.OwnerId, wishlist.OwnerId);
    }

    public async Task<WishlistItemBatchResult> TransferWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        TransferWishlistItemsRequest request,
        string requestingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var itemPublicIds = NormalizeBatchItemIds(request.ItemPublicIds);

        await using var context = await _contextFactory.CreateDbContextAsync();
        var source = await WishlistAccess.GetOwnedWishlistAsync(context, wishlistPublicId, requestingUserId);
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
        var wishlist = await WishlistAccess.GetOwnedWishlistAsync(context, wishlistPublicId, requestingUserId);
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
            .ToDictionary(g => g.Key, g => WishlistAccess.SanitizeComments(g.Select(comment => comment.ToModel()).ToList()));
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
                        WishlistAccess.SanitizeReservation(reservation, requestingUserId);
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

    private static void ValidateItemUrls(WishlistItemModel item)
    {
        ValidateExternalUrl(item.Url, nameof(item.Url));
        ValidateExternalUrl(item.Image, nameof(item.Image));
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
}