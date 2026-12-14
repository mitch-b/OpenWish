using OpenWish.Shared.Models;

namespace OpenWish.Shared.Services;

/// <summary>Manages who a wishlist owner has shared a wishlist with.</summary>
public interface IWishlistSharingService
{
    /// <summary>Grants a user permission to access a wishlist by its public ID.</summary>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="userId">The user ID to grant permission to.</param>
    /// <param name="permissionType">The permission level (e.g., "View", "Edit").</param>
    /// <param name="requestingUserId">The caller, who must own the wishlist.</param>
    /// <returns>The permission model.</returns>
    Task<WishlistPermissionModel> ShareWishlistByPublicIdAsync(string wishlistPublicId, string userId, string permissionType, string requestingUserId);

    /// <summary>Lists all users with permissions on a wishlist by its public ID.</summary>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="requestingUserId">The caller, who must own the wishlist.</param>
    /// <returns>Collection of permission models.</returns>
    Task<IEnumerable<WishlistPermissionModel>> GetWishlistPermissionsByPublicIdAsync(string wishlistPublicId, string requestingUserId);

    /// <summary>Removes a user's permission to access a wishlist by its public ID.</summary>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="userId">The user ID to remove permission from.</param>
    /// <param name="requestingUserId">The caller, who must own the wishlist.</param>
    /// <returns>True if permission was successfully removed.</returns>
    Task<bool> RemoveWishlistPermissionByPublicIdAsync(string wishlistPublicId, string userId, string requestingUserId);

    /// <summary>Lists all friends who have access to a wishlist by its public ID.</summary>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="requestingUserId">The caller, who must own the wishlist.</param>
    /// <returns>Collection of user models for friends with access.</returns>
    Task<IEnumerable<ApplicationUserModel>> GetFriendsWithAccessByPublicIdAsync(string wishlistPublicId, string requestingUserId);
}