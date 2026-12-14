using OpenWish.Shared.Models;

namespace OpenWish.Shared.Services;

/// <summary>Manages reservations on wishlist items, addressed by public identifiers.</summary>
public interface IWishlistItemReservationService
{
    /// <summary>Reserves an item by public wishlist and item IDs.</summary>
    /// <param name="isAnonymous">If true, the reservation is hidden from the wishlist owner.</param>
    /// <returns>True if the reservation was successfully created; false if the item is already reserved.</returns>
    Task<bool> ReserveItemByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId, bool isAnonymous = false);

    /// <summary>Cancels a user's reservation by public wishlist and item IDs.</summary>
    Task<bool> CancelReservationByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId);

    /// <summary>Retrieves the reservation on an item by public wishlist and item IDs, filtered by requestor access.</summary>
    Task<ItemReservationModel?> GetItemReservationByPublicIdAsync(string wishlistPublicId, string itemPublicId, string requestingUserId);
}