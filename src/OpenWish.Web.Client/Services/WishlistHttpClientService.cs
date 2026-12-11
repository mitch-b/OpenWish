using System.Net.Http.Json;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;

namespace OpenWish.Web.Client.Services;

public class WishlistHttpClientService(HttpClient httpClient) : IWishlistService
{
    private readonly HttpClient _httpClient = httpClient;
    private const string BaseUrl = "api/wishlists";

    public async Task<WishlistModel> CreateWishlistAsync(WishlistModel wishlist, string ownerId)
    {
        var response = await _httpClient.PostAsJsonAsync(BaseUrl, wishlist);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created wishlist.");
    }

    public async Task<WishlistModel> GetWishlistAsync(int id, string? userId = null)
    {
        return await _httpClient.GetFromJsonAsync<WishlistModel>($"{BaseUrl}/{id}")
            ?? throw new InvalidOperationException("Wishlist not found.");
    }

    public async Task<IEnumerable<WishlistModel>> GetUserWishlistsAsync(string userId, bool archived = false)
    {
        // Assuming userId is not required since the server knows the authenticated user
        return await _httpClient.GetFromJsonAsync<IEnumerable<WishlistModel>>(archived ? $"{BaseUrl}?archived=true" : BaseUrl)
            ?? Enumerable.Empty<WishlistModel>();
    }

    public async Task SetWishlistArchivedAsync(string publicId, string userId, bool archived)
    {
        using var response = await _httpClient.PutAsJsonAsync($"{BaseUrl}/{Uri.EscapeDataString(publicId)}/archived", archived);
        response.EnsureSuccessStatusCode();
    }

    public async Task<WishlistPublicLink> GetPublicLinkAsync(string publicId, string ownerId, bool replace = false)
    {
        var path = $"{BaseUrl}/{Uri.EscapeDataString(publicId)}/public-link";
        using var response = replace
            ? await _httpClient.PostAsJsonAsync(path, new { })
            : await _httpClient.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistPublicLink>()
            ?? throw new InvalidOperationException("Unable to deserialize the public link.");
    }

    public async Task<WishlistModel> UpdateWishlistAsync(int id, WishlistModel wishlist)
    {
        var response = await _httpClient.PutAsJsonAsync($"{BaseUrl}/{id}", wishlist);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated wishlist.");
    }

    public async Task DeleteWishlistAsync(int id)
    {
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/{id}");
        response.EnsureSuccessStatusCode();
    }

    // Wishlist Items
    public async Task<WishlistItemModel> AddItemToWishlistAsync(int wishlistId, WishlistItemModel item)
    {
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistId}/items", item);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created item.");
    }

    public async Task<WishlistItemModel> GetWishlistItemAsync(int wishlistId, int itemId)
    {
        return await _httpClient.GetFromJsonAsync<WishlistItemModel>($"{BaseUrl}/{wishlistId}/items/{itemId}")
            ?? throw new InvalidOperationException("Wishlist item not found.");
    }

    public async Task<IEnumerable<WishlistItemModel>> GetWishlistItemsAsync(int wishlistId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<WishlistItemModel>>($"{BaseUrl}/{wishlistId}/items")
            ?? Enumerable.Empty<WishlistItemModel>();
    }

    public async Task<WishlistItemModel> UpdateWishlistItemAsync(int wishlistId, int itemId, WishlistItemModel item)
    {
        var response = await _httpClient.PutAsJsonAsync($"{BaseUrl}/{wishlistId}/items/{itemId}", item);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated item.");
    }

    public async Task<bool> RemoveItemFromWishlistAsync(int wishlistId, int itemId)
    {
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/{wishlistId}/items/{itemId}");
        response.EnsureSuccessStatusCode();
        return true;
    }

    // Wishlist sharing and permissions
    public async Task<WishlistPermissionModel> ShareWishlistAsync(int wishlistId, string userId, string permissionType)
    {
        var shareRequest = new { userId, permissionType };
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistId}/permissions", shareRequest);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistPermissionModel>()
            ?? throw new InvalidOperationException("Unable to deserialize permission.");
    }

    public async Task<string> CreateSharingLinkAsync(int wishlistId, string permissionType, TimeSpan? expiration = null)
    {
        var linkRequest = new { permissionType, expiration };
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistId}/share-link", linkRequest);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    public async Task<bool> AcceptSharingLinkAsync(string token, string userId)
    {
        _ = userId;
        var response = await _httpClient.PostAsync($"{BaseUrl}/accept-link/{token}", content: null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<IEnumerable<WishlistPermissionModel>> GetWishlistPermissionsAsync(int wishlistId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<WishlistPermissionModel>>($"{BaseUrl}/{wishlistId}/permissions")
            ?? Enumerable.Empty<WishlistPermissionModel>();
    }

    public async Task<bool> RemoveWishlistPermissionAsync(int wishlistId, string userId)
    {
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/{wishlistId}/permissions/{userId}");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<IEnumerable<WishlistModel>> GetSharedWithMeWishlistsAsync(string userId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<WishlistModel>>($"{BaseUrl}/shared-with-me")
            ?? Enumerable.Empty<WishlistModel>();
    }

    public async Task<IEnumerable<WishlistModel>> GetEditableWishlistsAsync(string userId)
    {
        _ = userId;
        return await _httpClient.GetFromJsonAsync<IEnumerable<WishlistModel>>($"{BaseUrl}/editable")
            ?? Enumerable.Empty<WishlistModel>();
    }

    public async Task<IEnumerable<WishlistModel>> GetFriendsWishlistsAsync(string userId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<WishlistModel>>($"{BaseUrl}/friends")
            ?? Enumerable.Empty<WishlistModel>();
    }

    public async Task<bool> CanUserAccessWishlistAsync(int wishlistId, string userId)
    {
        _ = userId;
        return await _httpClient.GetFromJsonAsync<bool>($"{BaseUrl}/{wishlistId}/can-access");
    }

    public async Task<bool> CanUserEditWishlistAsync(int wishlistId, string userId)
    {
        _ = userId;
        return await _httpClient.GetFromJsonAsync<bool>($"{BaseUrl}/{wishlistId}/can-edit");
    }

    // Item comments
    public async Task<ItemCommentModel> AddCommentToItemAsync(int wishlistId, int itemId, string userId, string text)
    {
        _ = userId;
        var commentRequest = new { text };
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistId}/items/{itemId}/comments", commentRequest);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ItemCommentModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created comment.");
    }

    public async Task<IEnumerable<ItemCommentModel>> GetItemCommentsAsync(int wishlistId, int itemId, string requestingUserId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<ItemCommentModel>>($"{BaseUrl}/{wishlistId}/items/{itemId}/comments")
            ?? Enumerable.Empty<ItemCommentModel>();
    }

    public async Task<bool> RemoveItemCommentAsync(int commentId, string userId)
    {
        _ = userId;
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/comments/{commentId}");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    // Item reservations
    public async Task<bool> ReserveItemAsync(int wishlistId, int itemId, string userId, bool isAnonymous = false)
    {
        _ = userId;
        var reservationRequest = new { isAnonymous };
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistId}/items/{itemId}/reserve", reservationRequest);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<bool> CancelReservationAsync(int wishlistId, int itemId, string userId)
    {
        _ = userId;
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/{wishlistId}/items/{itemId}/reservation");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<ItemReservationModel?> GetItemReservationAsync(int wishlistId, int itemId, string requestingUserId)
    {
        var response = await _httpClient.GetAsync($"{BaseUrl}/{wishlistId}/items/{itemId}/reservation");

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        // An unreserved item is returned as 204 No Content.
        return response.StatusCode == System.Net.HttpStatusCode.NoContent
            ? null
            : await response.Content.ReadFromJsonAsync<ItemReservationModel>();
    }

    public async Task<bool> IsItemReservedAsync(int itemId)
    {
        throw new NotSupportedException("Use the viewer-aware reservation endpoint.");
    }

    // PublicId-based methods
    public async Task<WishlistModel> GetWishlistByPublicIdAsync(string publicId, string? userId = null)
    {
        return await _httpClient.GetFromJsonAsync<WishlistModel>($"{BaseUrl}/{publicId}")
            ?? throw new InvalidOperationException("Wishlist not found.");
    }

    public async Task<WishlistModel> UpdateWishlistByPublicIdAsync(
        string publicId,
        WishlistModel wishlist,
        string requestorId)
    {
        var response = await _httpClient.PutAsJsonAsync($"{BaseUrl}/{publicId}", wishlist);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated wishlist.");
    }

    public async Task DeleteWishlistByPublicIdAsync(string publicId)
    {
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/{publicId}");
        response.EnsureSuccessStatusCode();
    }

    public async Task<WishlistPermissionModel> ShareWishlistByPublicIdAsync(string wishlistPublicId, string userId, string permissionType)
    {
        var request = new { UserId = userId, PermissionType = permissionType };
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/permissions", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistPermissionModel>()
            ?? throw new InvalidOperationException("Unable to deserialize permission.");
    }

    public async Task<string> CreateSharingLinkByPublicIdAsync(string wishlistPublicId, string permissionType, TimeSpan? expiration = null)
    {
        var request = new { PermissionType = permissionType, Expiration = expiration };
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/share-link", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    public async Task<IEnumerable<WishlistPermissionModel>> GetWishlistPermissionsByPublicIdAsync(string wishlistPublicId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<WishlistPermissionModel>>($"{BaseUrl}/{wishlistPublicId}/permissions")
            ?? Enumerable.Empty<WishlistPermissionModel>();
    }

    public async Task<bool> RemoveWishlistPermissionByPublicIdAsync(string wishlistPublicId, string userId)
    {
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/{wishlistPublicId}/permissions/{userId}");
        response.EnsureSuccessStatusCode();
        // The API answers 200 with false when there was no direct grant to remove (for example, circle-only access).
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<bool> CanUserAccessWishlistByPublicIdAsync(string wishlistPublicId, string userId)
    {
        _ = userId;
        return await _httpClient.GetFromJsonAsync<bool>($"{BaseUrl}/{wishlistPublicId}/can-access");
    }

    public async Task<bool> CanUserEditWishlistByPublicIdAsync(string wishlistPublicId, string userId)
    {
        _ = userId;
        return await _httpClient.GetFromJsonAsync<bool>($"{BaseUrl}/{wishlistPublicId}/can-edit");
    }

    public async Task<WishlistItemModel> GetWishlistItemByPublicIdAsync(string wishlistPublicId, int itemId, string? requestingUserId = null)
    {
        _ = requestingUserId;
        return await _httpClient.GetFromJsonAsync<WishlistItemModel>($"{BaseUrl}/{wishlistPublicId}/items/{itemId}")
            ?? throw new InvalidOperationException("Wishlist item not found.");
    }

    public async Task<IEnumerable<WishlistItemModel>> GetWishlistItemsByPublicIdAsync(string wishlistPublicId, string? requestingUserId = null)
    {
        _ = requestingUserId;
        return await _httpClient.GetFromJsonAsync<IEnumerable<WishlistItemModel>>($"{BaseUrl}/{wishlistPublicId}/items")
            ?? Enumerable.Empty<WishlistItemModel>();
    }

    public async Task<WishlistItemModel> AddItemToWishlistByPublicIdAsync(string wishlistPublicId, WishlistItemModel item)
    {
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/items", item);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created item.");
    }

    public async Task<bool> RemoveItemFromWishlistByPublicIdAsync(string wishlistPublicId, int itemId, string userId)
    {
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/{wishlistPublicId}/items/{itemId}");
        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<bool> RemoveItemFromWishlistByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId)
    {
        _ = userId;
        var response = await _httpClient.DeleteAsync(ItemByPublicIdUrl(wishlistPublicId, itemPublicId));
        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<ItemCommentModel> AddCommentToItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string userId, string text)
    {
        _ = userId;
        var response = await _httpClient.PostAsJsonAsync(
            $"{ItemByPublicIdUrl(wishlistPublicId, itemPublicId)}/comments", new { Text = text });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ItemCommentModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created comment.");
    }

    public async Task<IEnumerable<ItemCommentModel>> GetItemCommentsByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string requestingUserId)
    {
        _ = requestingUserId;
        return await _httpClient.GetFromJsonAsync<IEnumerable<ItemCommentModel>>(
            $"{ItemByPublicIdUrl(wishlistPublicId, itemPublicId)}/comments")
            ?? Enumerable.Empty<ItemCommentModel>();
    }

    public async Task<bool> RemoveItemCommentByPublicIdAsync(string commentPublicId, string userId)
    {
        _ = userId;
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/comments/by-public-id/{Uri.EscapeDataString(commentPublicId)}");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<bool> ReserveItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string userId, bool isAnonymous = false)
    {
        _ = userId;
        var response = await _httpClient.PostAsJsonAsync(
            $"{ItemByPublicIdUrl(wishlistPublicId, itemPublicId)}/reserve", new { IsAnonymous = isAnonymous });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<bool> CancelReservationByPublicIdAsync(string wishlistPublicId, string itemPublicId, string userId)
    {
        _ = userId;
        var response = await _httpClient.DeleteAsync($"{ItemByPublicIdUrl(wishlistPublicId, itemPublicId)}/reservation");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<ItemReservationModel?> GetItemReservationByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, string requestingUserId)
    {
        _ = requestingUserId;
        var response = await _httpClient.GetAsync($"{ItemByPublicIdUrl(wishlistPublicId, itemPublicId)}/reservation");

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        // An unreserved item is returned as 204 No Content.
        return response.StatusCode == System.Net.HttpStatusCode.NoContent
            ? null
            : await response.Content.ReadFromJsonAsync<ItemReservationModel>();
    }

    private static string ItemByPublicIdUrl(string wishlistPublicId, string itemPublicId) =>
        $"{BaseUrl}/{Uri.EscapeDataString(wishlistPublicId)}/items/by-public-id/{Uri.EscapeDataString(itemPublicId)}";

    public async Task<WishlistItemModel> UpdateWishlistItemByPublicIdAsync(string wishlistPublicId, int itemId, WishlistItemModel item, string userId)
    {
        var response = await _httpClient.PutAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/items/{itemId}", item);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated item.");
    }

    public async Task<WishlistItemModel> UpdateWishlistItemByPublicIdAsync(
        string wishlistPublicId, string itemPublicId, WishlistItemModel item, string userId)
    {
        var response = await _httpClient.PutAsJsonAsync(
            $"{BaseUrl}/{wishlistPublicId}/items/by-public-id/{itemPublicId}", item);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated item.");
    }

    public async Task<WishlistItemModel> ConfirmWishlistItemStillWantedByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        string requestingUserId)
    {
        var response = await _httpClient.PostAsync($"{BaseUrl}/{wishlistPublicId}/items/{itemPublicId}/still-wanted", null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated item.");
    }

    public async Task<WishlistItemModel> SetWishlistItemReceivedByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        SetWishlistItemReceivedRequest request,
        string requestingUserId)
    {
        _ = requestingUserId;
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/items/{itemPublicId}/received", request);
        await EnsureBatchSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated item.");
    }

    public async Task<WishlistItemModel> SetWishlistItemArchivedByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        bool isArchived,
        string requestingUserId)
    {
        _ = requestingUserId;
        var response = await _httpClient.PutAsJsonAsync(
            $"{BaseUrl}/{wishlistPublicId}/items/{itemPublicId}/archived",
            new SetWishlistItemArchivedRequest { IsArchived = isArchived });
        await EnsureBatchSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated item.");
    }

    public async Task<WishlistItemModel> UpdateWishlistItemPinByPublicIdAsync(
        string wishlistPublicId,
        string itemPublicId,
        bool isPinned)
    {
        var response = await _httpClient.PutAsJsonAsync(
            $"{BaseUrl}/{wishlistPublicId}/items/{itemPublicId}/pin",
            new UpdateWishlistItemPinRequest { IsPinned = isPinned });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistItemModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated item.");
    }

    public async Task<IEnumerable<WishlistItemModel>> ReorderWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        ReorderWishlistItemsRequest request)
    {
        var response = await _httpClient.PutAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/items/order", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<IEnumerable<WishlistItemModel>>()
            ?? Enumerable.Empty<WishlistItemModel>();
    }

    public async Task<WishlistItemBatchResult> TransferWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        TransferWishlistItemsRequest request,
        string requestingUserId)
    {
        _ = requestingUserId;
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/items/transfer", request);
        await EnsureBatchSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<WishlistItemBatchResult>()
            ?? throw new InvalidOperationException("Unable to deserialize the result.");
    }

    public async Task<WishlistItemBatchResult> BulkUpdateWishlistItemsByPublicIdAsync(
        string wishlistPublicId,
        BulkUpdateWishlistItemsRequest request,
        string requestingUserId)
    {
        _ = requestingUserId;
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/items/bulk", request);
        await EnsureBatchSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<WishlistItemBatchResult>()
            ?? throw new InvalidOperationException("Unable to deserialize the result.");
    }

    private static async Task EnsureBatchSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = response.StatusCode == System.Net.HttpStatusCode.BadRequest
            ? await response.Content.ReadAsStringAsync()
            : string.Empty;
        throw new HttpRequestException(
            string.IsNullOrWhiteSpace(detail) ? UiText.Get("Web.ChangeNotSaved") : detail.Trim('"'),
            null,
            response.StatusCode);
    }

    public async Task<ItemCommentModel> AddCommentToItemByPublicIdAsync(string wishlistPublicId, int itemId, string userId, string text)
    {
        _ = userId;
        var request = new { Text = text };
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/items/{itemId}/comments", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ItemCommentModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created comment.");
    }

    public async Task<IEnumerable<ItemCommentModel>> GetItemCommentsByPublicIdAsync(string wishlistPublicId, int itemId, string requestingUserId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<ItemCommentModel>>($"{BaseUrl}/{wishlistPublicId}/items/{itemId}/comments")
            ?? Enumerable.Empty<ItemCommentModel>();
    }

    public async Task<bool> ReserveItemByPublicIdAsync(string wishlistPublicId, int itemId, string userId, bool isAnonymous = false)
    {
        _ = userId;
        var request = new { IsAnonymous = isAnonymous };
        var response = await _httpClient.PostAsJsonAsync($"{BaseUrl}/{wishlistPublicId}/items/{itemId}/reserve", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<bool> CancelReservationByPublicIdAsync(string wishlistPublicId, int itemId, string userId)
    {
        _ = userId;
        var response = await _httpClient.DeleteAsync($"{BaseUrl}/{wishlistPublicId}/items/{itemId}/reservation");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task<ItemReservationModel?> GetItemReservationByPublicIdAsync(
        string wishlistPublicId,
        int itemId,
        string requestingUserId)
    {
        var response = await _httpClient.GetAsync($"{BaseUrl}/{wishlistPublicId}/items/{itemId}/reservation");

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        // An unreserved item is returned as 204 No Content.
        return response.StatusCode == System.Net.HttpStatusCode.NoContent
            ? null
            : await response.Content.ReadFromJsonAsync<ItemReservationModel>();
    }

    public async Task<IEnumerable<ApplicationUserModel>> GetFriendsWithAccessAsync(int wishlistId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<ApplicationUserModel>>($"{BaseUrl}/{wishlistId}/friends-with-access")
            ?? [];
    }

    public async Task<IEnumerable<ApplicationUserModel>> GetFriendsWithAccessByPublicIdAsync(string wishlistPublicId)
    {
        return await _httpClient.GetFromJsonAsync<IEnumerable<ApplicationUserModel>>($"{BaseUrl}/{wishlistPublicId}/friends-with-access")
            ?? [];
    }
}