using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;

namespace OpenWish.Shared.Services;

/// <summary>Manages the ideas in a wishlist, addressed only by public wishlist and item identifiers.</summary>
public interface IWishlistItemService
{
    /// <summary>Lists all items in a wishlist by its public ID, filtered by requestor access.</summary>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="requestingUserId">The caller, who must be able to access the wishlist.</param>
    /// <returns>Collection of wishlist item models.</returns>
    Task<IEnumerable<WishlistItemModel>> GetWishlistItemsByPublicIdAsync(string wishlistPublicId, string requestingUserId);

    /// <summary>Adds a new item to a wishlist by its public ID.</summary>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="item">The item model to add.</param>
    /// <param name="requestingUserId">The caller, who must be able to edit the wishlist.</param>
    /// <returns>The created item model with generated ID.</returns>
    Task<WishlistItemModel> AddItemToWishlistByPublicIdAsync(string wishlistPublicId, WishlistItemModel item, string requestingUserId);

    /// <summary>Removes an item from a wishlist by public wishlist and item IDs after checking the caller can still edit it.</summary>
    Task<bool> RemoveItemFromWishlistByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId);

    /// <summary>Updates an item using only the public wishlist and item identifiers.</summary>
    Task<WishlistItemModel> UpdateWishlistItemByPublicIdAsync(string wishlistPublicId, string itemPublicId, WishlistItemModel item, string userId);

    /// <summary>
    /// Confirms the owner still wants an idea, which refreshes its last-updated time so it stops being flagged as stale.
    /// Only the wishlist owner may confirm.
    /// </summary>
    Task<WishlistItemModel> ConfirmWishlistItemStillWantedByPublicIdAsync(string wishlistPublicId, string itemPublicId, string requestingUserId);

    /// <summary>
    /// Marks an idea as received (hiding it from the active list for everyone but the owner) or moves it back.
    /// Only the wishlist owner may do this, and for event lists only once the event date has passed.
    /// An optional thank-you is delivered silently to whoever reserved the item, if anyone did.
    /// </summary>
    Task<WishlistItemModel> SetWishlistItemReceivedByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        SetWishlistItemReceivedRequest request,
        string requestingUserId);

    /// <summary>
    /// Archives an idea (hiding it from the active list and from everyone but the owner) or restores it. Only the
    /// wishlist owner may do this; ideas already marked as received cannot be archived.
    /// </summary>
    Task<WishlistItemModel> SetWishlistItemArchivedByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        bool isArchived,
        string requestingUserId);

    /// <summary>Sets whether an item is highlighted as one of the wishlist owner's most wanted ideas.</summary>
    Task<WishlistItemModel> UpdateWishlistItemPinByPublicIdAsync(string wishlistPublicId, string itemPublicId, bool isPinned, string requestingUserId);

    /// <summary>Persists the complete custom order of all active items in a wishlist.</summary>
    Task<IEnumerable<WishlistItemModel>> ReorderWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        ReorderWishlistItemsRequest request,
        string requestingUserId);

    /// <summary>Moves or copies the owner's ideas into another wishlist the same owner has.</summary>
    Task<WishlistItemBatchResult> TransferWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        TransferWishlistItemsRequest request,
        string requestingUserId);

    /// <summary>Sets the priority, most-wanted state, or removes several of the owner's ideas at once.</summary>
    Task<WishlistItemBatchResult> BulkUpdateWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        BulkUpdateWishlistItemsRequest request,
        string requestingUserId);
}