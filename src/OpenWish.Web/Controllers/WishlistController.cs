using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;
using OpenWish.Web.Services;

namespace OpenWish.Web.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]s")]
public class WishlistController(IWishlistService wishlistService, ApiUserContextService userContextService) : ControllerBase
{
    private readonly IWishlistService _wishlistService = wishlistService;
    private readonly ApiUserContextService _userContextService = userContextService;

    [HttpGet]
    public async Task<ActionResult<IEnumerable<WishlistModel>>> GetWishlists([FromQuery] bool archived = false)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        var wishlists = await _wishlistService.GetUserWishlistsAsync(userId, archived);
        return Ok(wishlists);
    }

    [HttpPut("{publicId}/archived")]
    public async Task<IActionResult> SetWishlistArchived(string publicId, [FromBody] bool archived)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            await _wishlistService.SetWishlistArchivedAsync(publicId, userId, archived);
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpGet("{publicId}/public-link")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<ActionResult<WishlistPublicLink>> GetPublicLink(string publicId) =>
        ResolvePublicLinkAsync(publicId, replace: false);

    [HttpPost("{publicId}/public-link")]
    [Consumes("application/json")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<ActionResult<WishlistPublicLink>> ReplacePublicLink(string publicId) =>
        ResolvePublicLinkAsync(publicId, replace: true);

    private async Task<ActionResult<WishlistPublicLink>> ResolvePublicLinkAsync(string publicId, bool replace)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            return Ok(await _wishlistService.GetPublicLinkAsync(publicId, userId, replace));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpGet("{publicId}")]
    public async Task<ActionResult<WishlistModel>> GetWishlist(string publicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(publicId, userId);
            return Ok(wishlist);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost]
    public async Task<ActionResult<WishlistModel>> CreateWishlist(WishlistModel wishlist)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var createdWishlist = await _wishlistService.CreateWishlistAsync(wishlist, userId);
            return CreatedAtAction(nameof(GetWishlist), new { publicId = createdWishlist.PublicId }, createdWishlist);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPut("{publicId}")]
    public async Task<IActionResult> UpdateWishlist(string publicId, WishlistModel wishlist)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var updatedWishlist = await _wishlistService.UpdateWishlistByPublicIdAsync(publicId, wishlist, userId);
            return Ok(updatedWishlist);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("{publicId}")]
    public async Task<IActionResult> DeleteWishlist(string publicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(publicId, userId))
        {
            return Forbid();
        }

        var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(publicId, userId);
        if (wishlist.OwnerId != userId)
        {
            return Forbid();
        }

        await _wishlistService.DeleteWishlistByPublicIdAsync(publicId);
        return NoContent();
    }

    [HttpGet("{wishlistPublicId}/items")]
    public async Task<ActionResult<IEnumerable<WishlistItemModel>>> GetWishlistItems(string wishlistPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            // Check if user can access the wishlist first
            var canAccess = await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (!canAccess)
            {
                return Forbid();
            }

            var items = await _wishlistService.GetWishlistItemsByPublicIdAsync(wishlistPublicId, userId);
            return Ok(items);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpGet("{wishlistPublicId}/items/{itemId}")]
    public async Task<ActionResult<WishlistItemModel>> GetWishlistItem(string wishlistPublicId, int itemId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            // Check if user can access the wishlist first
            var canAccess = await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (!canAccess)
            {
                return Forbid();
            }

            var item = await _wishlistService.GetWishlistItemByPublicIdAsync(wishlistPublicId, itemId, userId);
            return Ok(item);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPost("{wishlistPublicId}/items")]
    public async Task<ActionResult<WishlistItemModel>> AddItemToWishlist(string wishlistPublicId, WishlistItemModel item)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            // Check if user can edit the wishlist
            var canEdit = await _wishlistService.CanUserEditWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (!canEdit)
            {
                return Forbid();
            }

            var addedItem = await _wishlistService.AddItemToWishlistByPublicIdAsync(wishlistPublicId, item);
            return CreatedAtAction(nameof(GetWishlistItem), new { wishlistPublicId, itemId = addedItem.Id }, addedItem);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPut("{wishlistPublicId}/items/{itemId}")]
    public async Task<IActionResult> UpdateWishlistItem(string wishlistPublicId, int itemId, WishlistItemModel item)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            // Check if user can edit the wishlist
            var canEdit = await _wishlistService.CanUserEditWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (!canEdit)
            {
                return Forbid();
            }

            var updatedItem = await _wishlistService.UpdateWishlistItemByPublicIdAsync(wishlistPublicId, itemId, item, userId);
            return Ok(updatedItem);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPut("{wishlistPublicId}/items/by-public-id/{itemPublicId}")]
    public async Task<IActionResult> UpdateWishlistItemByPublicId(string wishlistPublicId, string itemPublicId, WishlistItemModel item)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!string.Equals(itemPublicId, item.PublicId, StringComparison.Ordinal))
        {
            return BadRequest();
        }

        try
        {
            if (!await _wishlistService.CanUserEditWishlistByPublicIdAsync(wishlistPublicId, userId))
            {
                return Forbid();
            }

            return Ok(await _wishlistService.UpdateWishlistItemByPublicIdAsync(wishlistPublicId, itemPublicId, item, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{wishlistPublicId}/items/{itemPublicId}/still-wanted")]
    public async Task<IActionResult> ConfirmWishlistItemStillWanted(string wishlistPublicId, string itemPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            return Ok(await _wishlistService.ConfirmWishlistItemStillWantedByPublicIdAsync(wishlistPublicId, itemPublicId, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost("{wishlistPublicId}/items/{itemPublicId}/received")]
    public async Task<IActionResult> SetWishlistItemReceived(
        string wishlistPublicId,
        string itemPublicId,
        [FromBody] SetWishlistItemReceivedRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            return Ok(await _wishlistService.SetWishlistItemReceivedByPublicIdAsync(wishlistPublicId, itemPublicId, request, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPut("{wishlistPublicId}/items/{itemPublicId}/archived")]
    public async Task<IActionResult> SetWishlistItemArchived(
        string wishlistPublicId,
        string itemPublicId,
        [FromBody] SetWishlistItemArchivedRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            return Ok(await _wishlistService.SetWishlistItemArchivedByPublicIdAsync(wishlistPublicId, itemPublicId, request.IsArchived, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPut("{wishlistPublicId}/items/{itemPublicId}/pin")]
    public async Task<IActionResult> UpdateWishlistItemPin(
        string wishlistPublicId,
        string itemPublicId,
        [FromBody] UpdateWishlistItemPinRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (wishlist.OwnerId != userId)
            {
                return Forbid();
            }

            return Ok(await _wishlistService.UpdateWishlistItemPinByPublicIdAsync(
                wishlistPublicId,
                itemPublicId,
                request.IsPinned));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPut("{wishlistPublicId}/items/order")]
    public async Task<IActionResult> ReorderWishlistItems(
        string wishlistPublicId,
        [FromBody] ReorderWishlistItemsRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (wishlist.OwnerId != userId)
            {
                return Forbid();
            }

            return Ok(await _wishlistService.ReorderWishlistItemsByPublicIdAsync(wishlistPublicId, request));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{wishlistPublicId}/items/transfer")]
    public async Task<IActionResult> TransferWishlistItems(
        string wishlistPublicId,
        [FromBody] TransferWishlistItemsRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            return Ok(await _wishlistService.TransferWishlistItemsByPublicIdAsync(wishlistPublicId, request, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{wishlistPublicId}/items/bulk")]
    public async Task<IActionResult> BulkUpdateWishlistItems(
        string wishlistPublicId,
        [FromBody] BulkUpdateWishlistItemsRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            return Ok(await _wishlistService.BulkUpdateWishlistItemsByPublicIdAsync(wishlistPublicId, request, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("{wishlistPublicId}/items/{itemId}")]
    public async Task<IActionResult> RemoveItemFromWishlist(string wishlistPublicId, int itemId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            // Check if user can edit the wishlist
            var canEdit = await _wishlistService.CanUserEditWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (!canEdit)
            {
                return Forbid();
            }

            var result = await _wishlistService.RemoveItemFromWishlistByPublicIdAsync(wishlistPublicId, itemId, userId);
            if (!result)
            {
                return NotFound();
            }
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpDelete("{wishlistPublicId}/items/by-public-id/{itemPublicId}")]
    public async Task<IActionResult> RemoveItemFromWishlistByPublicId(string wishlistPublicId, string itemPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var canEdit = await _wishlistService.CanUserEditWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (!canEdit)
            {
                return Forbid();
            }

            var result = await _wishlistService.RemoveItemFromWishlistByPublicIdAsync(wishlistPublicId, itemPublicId, userId);
            if (!result)
            {
                return NotFound();
            }
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    // Wishlist sharing endpoints
    [HttpPost("{wishlistPublicId}/permissions")]
    public async Task<ActionResult<WishlistPermissionModel>> ShareWishlist(string wishlistPublicId, [FromBody] ShareRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
        {
            return Forbid();
        }

        var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(wishlistPublicId, userId);
        if (wishlist.OwnerId != userId)
        {
            return Forbid();
        }

        var permission = await _wishlistService.ShareWishlistByPublicIdAsync(wishlistPublicId, request.UserId, request.PermissionType);
        return Ok(permission);
    }

    [HttpPost("{wishlistPublicId}/share-link")]
    public async Task<ActionResult<string>> CreateSharingLink(string wishlistPublicId, [FromBody] SharingLinkRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
        {
            return Forbid();
        }

        var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(wishlistPublicId, userId);
        if (wishlist.OwnerId != userId)
        {
            return Forbid();
        }

        var token = await _wishlistService.CreateSharingLinkByPublicIdAsync(wishlistPublicId, request.PermissionType, request.Expiration);
        return Ok(token);
    }

    [HttpPost("accept-link/{token}")]
    public async Task<ActionResult<bool>> AcceptSharingLink(string token)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var result = await _wishlistService.AcceptSharingLinkAsync(token, userId);
        return Ok(result);
    }

    [HttpGet("{wishlistPublicId}/permissions")]
    public async Task<ActionResult<IEnumerable<WishlistPermissionModel>>> GetWishlistPermissions(string wishlistPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
        {
            return Forbid();
        }

        var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(wishlistPublicId, userId);
        if (wishlist.OwnerId != userId)
        {
            return Forbid();
        }

        var permissions = await _wishlistService.GetWishlistPermissionsByPublicIdAsync(wishlistPublicId);
        return Ok(permissions);
    }

    [HttpDelete("{wishlistPublicId}/permissions/{userId}")]
    public async Task<ActionResult<bool>> RemovePermission(string wishlistPublicId, string userId)
    {
        var requestingUserId = await _userContextService.GetUserIdAsync();
        if (requestingUserId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, requestingUserId))
        {
            return Forbid();
        }

        var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(wishlistPublicId, requestingUserId);
        if (wishlist.OwnerId != requestingUserId)
        {
            return Forbid();
        }

        var result = await _wishlistService.RemoveWishlistPermissionByPublicIdAsync(wishlistPublicId, userId);
        return Ok(result);
    }

    [HttpGet("shared-with-me")]
    public async Task<ActionResult<IEnumerable<WishlistModel>>> GetSharedWithMe()
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var wishlists = await _wishlistService.GetSharedWithMeWishlistsAsync(userId);
        return Ok(wishlists);
    }

    [HttpGet("editable")]
    public async Task<ActionResult<IEnumerable<WishlistModel>>> GetEditableWishlists()
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var wishlists = await _wishlistService.GetEditableWishlistsAsync(userId);
        return Ok(wishlists);
    }

    [HttpGet("friends")]
    public async Task<ActionResult<IEnumerable<WishlistModel>>> GetFriendsWishlists()
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var wishlists = await _wishlistService.GetFriendsWishlistsAsync(userId);
        return Ok(wishlists);
    }

    [HttpGet("{wishlistPublicId}/can-access")]
    public async Task<ActionResult<bool>> CanUserAccess(string wishlistPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var result = await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId);
        return Ok(result);
    }

    [HttpGet("{wishlistPublicId}/can-edit")]
    public async Task<ActionResult<bool>> CanUserEdit(string wishlistPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var result = await _wishlistService.CanUserEditWishlistByPublicIdAsync(wishlistPublicId, userId);
        return Ok(result);
    }

    // Item comments endpoints
    [HttpPost("{wishlistPublicId}/items/{itemId}/comments")]
    public async Task<ActionResult<ItemCommentModel>> AddComment(string wishlistPublicId, int itemId, [FromBody] CommentRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
        {
            return Forbid();
        }

        try
        {
            return Ok(await _wishlistService.AddCommentToItemByPublicIdAsync(wishlistPublicId, itemId, userId, request.Text));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("{wishlistPublicId}/items/{itemId}/comments")]
    public async Task<ActionResult<IEnumerable<ItemCommentModel>>> GetComments(string wishlistPublicId, int itemId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
        {
            return Forbid();
        }

        try
        {
            return Ok(await _wishlistService.GetItemCommentsByPublicIdAsync(wishlistPublicId, itemId, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpDelete("comments/{commentId}")]
    public async Task<ActionResult<bool>> RemoveComment(int commentId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var result = await _wishlistService.RemoveItemCommentAsync(commentId, userId);
        return Ok(result);
    }

    // Item reservations endpoints
    [HttpPost("{wishlistPublicId}/items/{itemId}/reserve")]
    public async Task<ActionResult<bool>> ReserveItem(string wishlistPublicId, int itemId, [FromBody] ReservationRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
        {
            return Forbid();
        }

        try
        {
            return Ok(await _wishlistService.ReserveItemByPublicIdAsync(wishlistPublicId, itemId, userId, request.IsAnonymous));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpDelete("{wishlistPublicId}/items/{itemId}/reservation")]
    public async Task<ActionResult<bool>> CancelReservation(string wishlistPublicId, int itemId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var result = await _wishlistService.CancelReservationByPublicIdAsync(wishlistPublicId, itemId, userId);
        return Ok(result);
    }

    [HttpGet("{wishlistPublicId}/items/{itemId}/reservation")]
    public async Task<ActionResult<ItemReservationModel>> GetReservation(string wishlistPublicId, int itemId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
        {
            return Forbid();
        }

        try
        {
            return Ok(await _wishlistService.GetItemReservationByPublicIdAsync(wishlistPublicId, itemId, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPost("{wishlistPublicId}/items/by-public-id/{itemPublicId}/comments")]
    public async Task<ActionResult<ItemCommentModel>> AddCommentByPublicId(
        string wishlistPublicId, string itemPublicId, [FromBody] CommentRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
            {
                return Forbid();
            }

            return Ok(await _wishlistService.AddCommentToItemByPublicIdAsync(wishlistPublicId, itemPublicId, userId, request.Text));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("{wishlistPublicId}/items/by-public-id/{itemPublicId}/comments")]
    public async Task<ActionResult<IEnumerable<ItemCommentModel>>> GetCommentsByPublicId(string wishlistPublicId, string itemPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
            {
                return Forbid();
            }

            return Ok(await _wishlistService.GetItemCommentsByPublicIdAsync(wishlistPublicId, itemPublicId, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpDelete("comments/by-public-id/{commentPublicId}")]
    public async Task<ActionResult<bool>> RemoveCommentByPublicId(string commentPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        return Ok(await _wishlistService.RemoveItemCommentByPublicIdAsync(commentPublicId, userId));
    }

    [HttpPost("{wishlistPublicId}/items/by-public-id/{itemPublicId}/reserve")]
    public async Task<ActionResult<bool>> ReserveItemByPublicId(
        string wishlistPublicId, string itemPublicId, [FromBody] ReservationRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
            {
                return Forbid();
            }

            return Ok(await _wishlistService.ReserveItemByPublicIdAsync(wishlistPublicId, itemPublicId, userId, request.IsAnonymous));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpDelete("{wishlistPublicId}/items/by-public-id/{itemPublicId}/reservation")]
    public async Task<ActionResult<bool>> CancelReservationByPublicId(string wishlistPublicId, string itemPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            return Ok(await _wishlistService.CancelReservationByPublicIdAsync(wishlistPublicId, itemPublicId, userId));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("{wishlistPublicId}/items/by-public-id/{itemPublicId}/reservation")]
    public async Task<ActionResult<ItemReservationModel>> GetReservationByPublicId(string wishlistPublicId, string itemPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            if (!await _wishlistService.CanUserAccessWishlistByPublicIdAsync(wishlistPublicId, userId))
            {
                return Forbid();
            }

            var reservation = await _wishlistService.GetItemReservationByPublicIdAsync(wishlistPublicId, itemPublicId, userId);
            return reservation is null ? NoContent() : Ok(reservation);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("{wishlistPublicId}/friends-with-access")]
    public async Task<ActionResult<IEnumerable<ApplicationUserModel>>> GetFriendsWithAccess(string wishlistPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            // Verify the requesting user is the owner of the wishlist
            var wishlist = await _wishlistService.GetWishlistByPublicIdAsync(wishlistPublicId, userId);
            if (wishlist.OwnerId != userId)
            {
                return Forbid();
            }

            var friends = await _wishlistService.GetFriendsWithAccessByPublicIdAsync(wishlistPublicId);
            return Ok(friends);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    public class ShareRequest
    {
        public required string UserId { get; set; }
        public required string PermissionType { get; set; }
    }

    public class SharingLinkRequest
    {
        public required string PermissionType { get; set; }
        public TimeSpan? Expiration { get; set; }
    }

    public class CommentRequest
    {
        public required string Text { get; set; }
    }

    public class ReservationRequest
    {
        public bool IsAnonymous { get; set; }
    }
}