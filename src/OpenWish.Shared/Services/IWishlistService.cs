using OpenWish.Shared.Models;

namespace OpenWish.Shared.Services;

/// <summary>
/// Manages wishlists themselves: creation, retrieval, settings, archiving, public links and access checks.
/// Items, sharing, comments and reservations live in their own services.
/// </summary>
public interface IWishlistService
{
    /// <summary>Creates a new wishlist owned by the specified user.</summary>
    /// <param name="wishlist">The wishlist model containing name, description, and other details.</param>
    /// <param name="ownerId">The user ID of the wishlist owner.</param>
    /// <returns>The created wishlist model with generated public ID.</returns>
    Task<WishlistModel> CreateWishlistAsync(WishlistModel wishlist, string ownerId);

    /// <summary>Retrieves a wishlist by its public ID, suitable for discovery and sharing links.</summary>
    /// <param name="publicId">The public wishlist identifier.</param>
    /// <param name="userId">Optional user ID for access-level filtering.</param>
    /// <returns>The wishlist model if accessible.</returns>
    Task<WishlistModel> GetWishlistByPublicIdAsync(string publicId, string? userId = null);

    /// <summary>Lists all wishlists owned by the specified user.</summary>
    /// <param name="userId">The owner's user ID.</param>
    /// <returns>Collection of wishlist models owned by the user.</returns>
    Task<IEnumerable<WishlistModel>> GetUserWishlistsAsync(string userId, bool archived = false);
    Task SetWishlistArchivedAsync(string publicId, string userId, bool archived);
    Task<WishlistPublicLink> GetPublicLinkAsync(string publicId, string ownerId, bool replace = false);

    /// <summary>Updates a wishlist by its public ID, verifying the requestor has edit permission.</summary>
    /// <param name="publicId">The public wishlist identifier.</param>
    /// <param name="wishlist">The updated wishlist model.</param>
    /// <param name="requestorId">The user ID of the requestor for permission verification.</param>
    /// <returns>The updated wishlist model.</returns>
    Task<WishlistModel> UpdateWishlistByPublicIdAsync(string publicId, WishlistModel wishlist, string requestorId);

    /// <summary>Soft-deletes a wishlist by its public ID.</summary>
    /// <param name="publicId">The public wishlist identifier.</param>
    /// <param name="requestingUserId">The caller, who must own the wishlist.</param>
    Task DeleteWishlistByPublicIdAsync(string publicId, string requestingUserId);

    /// <summary>
    /// Lists every wishlist a user can add items to: their own, wishlists shared with edit access,
    /// and collaborative event wishlists for events they belong to.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <returns>Collection of wishlists the user can edit.</returns>
    Task<IEnumerable<WishlistModel>> GetEditableWishlistsAsync(string userId);

    /// <summary>Lists all wishlists owned by the user's friends.</summary>
    /// <param name="userId">The user ID.</param>
    /// <returns>Collection of friend wishlists.</returns>
    Task<IEnumerable<WishlistModel>> GetFriendsWishlistsAsync(string userId);

    /// <summary>Checks if a user has read access to a wishlist by its public ID.</summary>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="userId">The user ID to check access for.</param>
    /// <returns>True if the user can access the wishlist.</returns>
    Task<bool> CanUserAccessWishlistByPublicIdAsync(string wishlistPublicId, string userId);

    /// <summary>Checks if a user has edit access to a wishlist by its public ID.</summary>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="userId">The user ID to check edit access for.</param>
    /// <returns>True if the user can edit the wishlist.</returns>
    Task<bool> CanUserEditWishlistByPublicIdAsync(string wishlistPublicId, string userId);
}