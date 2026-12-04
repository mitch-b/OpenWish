using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;
using OpenWish.Web.Services;

namespace OpenWish.Web.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]s")]
public class EventController(IEventService eventService, ApiUserContextService userContextService) : ControllerBase
{
    private readonly IEventService _eventService = eventService;
    private readonly ApiUserContextService _userContextService = userContextService;

    [HttpPost("{eventPublicId}/invitations/{participantPublicId}/guest-access/{operation}")]
    [EnableRateLimiting("invitations")]
    public async Task<IActionResult> ManageGuestAccess(string eventPublicId, string participantPublicId, string operation)
    {
        var ownerId = await _userContextService.GetUserIdAsync();
        if (ownerId is null)
        {
            return Unauthorized();
        }
        try
        {
            if (operation == "send")
            {
                await _eventService.SendGuestAccessAsync(eventPublicId, participantPublicId, ownerId);
            }
            else if (operation == "revoke")
            {
                await _eventService.RevokeGuestAccessAsync(eventPublicId, participantPublicId, ownerId);
            }
            else if (operation == "remove")
            {
                await _eventService.RemoveGuestParticipantAsync(eventPublicId, participantPublicId, ownerId);
            }
            else
            {
                return BadRequest("Choose send, revoke, or remove.");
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
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    [HttpPost("{eventPublicId}/invitations/{participantPublicId}/accept")]
    [EnableRateLimiting("invitations")]
    public async Task<IActionResult> AcceptInvitationForParticipant(string eventPublicId, string participantPublicId, [FromBody] OrganizerAcceptInvitationRequest request)
    {
        var ownerId = await _userContextService.GetUserIdAsync();
        if (ownerId is null)
        {
            return Unauthorized();
        }
        try
        {
            await _eventService.AcceptInvitationForParticipantAsync(eventPublicId, participantPublicId, request, ownerId);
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
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<EventModel>>> GetEvents()
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        var events = await _eventService.GetUserEventsAsync(userId);
        return Ok(events);
    }

    [HttpGet("{publicId}")]
    public async Task<ActionResult<EventModel>> GetEvent(string publicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var evt = await _eventService.GetEventByPublicIdAsync(publicId, userId);
            return Ok(evt);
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

    [HttpGet("{publicId}/calendar.ics")]
    public async Task<IActionResult> GetCalendarFile(string publicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var evt = await _eventService.GetEventByPublicIdAsync(publicId, userId);
            if (!EventCalendar.CanDownload(evt, userId))
            {
                return Forbid();
            }

            var eventUrl = $"{Request.Scheme}://{Request.Host}/events/{Uri.EscapeDataString(evt.PublicId)}";
            var calendar = EventCalendar.BuildIcs(evt, eventUrl, DateTimeOffset.UtcNow);
            return File(System.Text.Encoding.UTF8.GetBytes(calendar), "text/calendar; charset=utf-8", EventCalendar.FileName(evt));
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
    public async Task<ActionResult<EventModel>> CreateEvent(EventModel eventModel)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var createdEvent = await _eventService.CreateEventAsync(eventModel, userId);
            return CreatedAtAction(nameof(GetEvent), new { publicId = createdEvent.PublicId }, createdEvent);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPut("{publicId}")]
    public async Task<IActionResult> UpdateEvent(string publicId, EventModel eventModel)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var updatedEvent = await _eventService.UpdateEventByPublicIdAsync(publicId, eventModel, userId);
            return Ok(updatedEvent);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("{publicId}")]
    public async Task<IActionResult> DeleteEvent(string publicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            await _eventService.DeleteEventByPublicIdAsync(publicId, userId);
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

    [HttpPost("{eventPublicId}/users")]
    public async Task<IActionResult> AddUserToEvent(string eventPublicId, [FromBody] AddUserToEventRequest request)
    {
        var requestorId = await _userContextService.GetUserIdAsync();
        if (requestorId is null)
        {
            return Unauthorized();
        }

        try
        {
            var result = await _eventService.AddUserToEventByPublicIdAsync(
                eventPublicId,
                request.UserId,
                requestorId,
                request.Role);
            return result ? NoContent() : NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpDelete("{eventPublicId}/users/{userId}")]
    public async Task<IActionResult> RemoveUserFromEvent(string eventPublicId, string userId)
    {
        var requestorId = await _userContextService.GetUserIdAsync();
        if (requestorId is null)
        {
            return Unauthorized();
        }

        try
        {
            var result = await _eventService.RemoveUserFromEventByPublicIdAsync(eventPublicId, userId, requestorId);
            if (!result)
            {
                return NotFound();
            }

            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("{eventPublicId}/wishlists")]
    public async Task<ActionResult<IEnumerable<WishlistModel>>> GetEventWishlists(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var wishlists = await _eventService.GetEventWishlistsByPublicIdAsync(eventPublicId, userId);
            return Ok(wishlists);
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

    [HttpPost("{eventPublicId}/wishlists")]
    public async Task<ActionResult<WishlistModel>> CreateEventWishlist(string eventPublicId, [FromBody] WishlistModel wishlist)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var createdWishlist = await _eventService.CreateEventWishlistByPublicIdAsync(eventPublicId, wishlist, userId);
            return Ok(createdWishlist);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{eventPublicId}/wishlists/attach")]
    public async Task<ActionResult<WishlistModel>> AttachWishlistToEvent(string eventPublicId, [FromBody] AttachWishlistToEventRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var wishlist = await _eventService.AttachWishlistByPublicIdAsync(eventPublicId, request.WishlistPublicId, userId);
            return Ok(wishlist);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("{eventPublicId}/wishlists/{wishlistPublicId}")]
    public async Task<IActionResult> DetachWishlistFromEvent(string eventPublicId, string wishlistPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var result = await _eventService.DetachWishlistByPublicIdAsync(eventPublicId, wishlistPublicId, userId);
            if (!result)
            {
                return NotFound();
            }

            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
    }

    [HttpGet("{eventPublicId}/reservations/mine")]
    public async Task<ActionResult<IEnumerable<EventReservedItemModel>>> GetMyReservedItems(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var items = await _eventService.GetReservedItemsForUserByPublicIdAsync(eventPublicId, userId);
            return Ok(items);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
    }

    // Event Invitation Endpoints

    [HttpPost("{eventPublicId}/invitations/user/{userId}")]
    [EnableRateLimiting("invitations")]
    public async Task<ActionResult<EventUserModel>> InviteUserToEvent(string eventPublicId, string userId)
    {
        var inviterId = await _userContextService.GetUserIdAsync();
        if (inviterId is null)
        {
            return Unauthorized();
        }
        try
        {
            var invitation = await _eventService.InviteUserToEventByPublicIdAsync(eventPublicId, inviterId, userId);
            return Ok(invitation);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{eventPublicId}/invitations/email")]
    [EnableRateLimiting("invitations")]
    public async Task<ActionResult<EventUserModel>> InviteByEmailToEvent(string eventPublicId, [FromBody] InviteByEmailRequest request)
    {
        var inviterId = await _userContextService.GetUserIdAsync();
        if (inviterId is null)
        {
            return Unauthorized();
        }
        try
        {
            var invitation = await _eventService.InviteByEmailToEventByPublicIdAsync(eventPublicId, inviterId, request.Email);
            return Ok(invitation);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    [HttpGet("{eventPublicId}/invitations")]
    public async Task<ActionResult<IEnumerable<EventUserModel>>> GetEventInvitations(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var invitations = await _eventService.GetEventInvitationsByPublicIdAsync(eventPublicId, userId);
            return Ok(invitations);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPost("{eventPublicId}/invitations/claim")]
    public async Task<ActionResult<EventUserModel>> ClaimEventInvitation(string eventPublicId, [FromBody] ClaimEventInviteRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var invitation = await _eventService.ClaimEventInvitationByEmailAsync(eventPublicId, userId, request.Email);
            if (invitation is null)
            {
                return NoContent();
            }

            return Ok(invitation);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (KeyNotFoundException)
        {
            return NotFound("This event is no longer available.");
        }
    }

    [HttpPost("invitations/{eventUserId}/accept")]
    public async Task<IActionResult> AcceptEventInvitation(int eventUserId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        var result = await _eventService.AcceptEventInvitationAsync(eventUserId, userId);
        if (!result)
        {
            return NotFound();
        }
        return NoContent();
    }

    [HttpPost("invitations/by-public-id/{eventUserPublicId}/accept")]
    public async Task<IActionResult> AcceptEventInvitationByPublicId(string eventUserPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        var result = await _eventService.AcceptEventInvitationByPublicIdAsync(eventUserPublicId, userId);
        if (!result)
        {
            return NotFound();
        }
        return NoContent();
    }

    [HttpPost("invitations/{eventUserId}/reject")]
    public async Task<IActionResult> RejectEventInvitation(int eventUserId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        var result = await _eventService.RejectEventInvitationAsync(eventUserId, userId);
        if (!result)
        {
            return NotFound();
        }
        return NoContent();
    }

    [HttpPost("invitations/by-public-id/{eventUserPublicId}/reject")]
    public async Task<IActionResult> RejectEventInvitationByPublicId(string eventUserPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        var result = await _eventService.RejectEventInvitationByPublicIdAsync(eventUserPublicId, userId);
        if (!result)
        {
            return NotFound();
        }
        return NoContent();
    }

    [HttpDelete("invitations/{eventUserId}")]
    public async Task<IActionResult> CancelEventInvitation(int eventUserId)
    {
        var inviterId = await _userContextService.GetUserIdAsync();
        if (inviterId is null)
        {
            return Unauthorized();
        }
        try
        {
            var result = await _eventService.CancelEventInvitationAsync(eventUserId, inviterId);
            if (!result)
            {
                return NotFound();
            }
            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("invitations/by-public-id/{eventUserPublicId}")]
    public async Task<IActionResult> CancelEventInvitationByPublicId(string eventUserPublicId)
    {
        var inviterId = await _userContextService.GetUserIdAsync();
        if (inviterId is null)
        {
            return Unauthorized();
        }
        try
        {
            var result = await _eventService.CancelEventInvitationByPublicIdAsync(eventUserPublicId, inviterId);
            if (!result)
            {
                return NotFound();
            }
            return NoContent();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("invitations/by-public-id/{eventUserPublicId}/resend")]
    public async Task<IActionResult> ResendEventInvitationByPublicId(string eventUserPublicId)
    {
        var inviterId = await _userContextService.GetUserIdAsync();
        if (inviterId is null)
        {
            return Unauthorized();
        }
        try
        {
            var result = await _eventService.ResendEventInvitationByPublicIdAsync(eventUserPublicId, inviterId);
            if (!result)
            {
                return NotFound();
            }
            return NoContent();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    [HttpPost("invitations/{eventUserId}/resend")]
    public async Task<IActionResult> ResendEventInvitation(int eventUserId)
    {
        var inviterId = await _userContextService.GetUserIdAsync();
        if (inviterId is null)
        {
            return Unauthorized();
        }
        try
        {
            var result = await _eventService.ResendEventInvitationAsync(eventUserId, inviterId);
            if (!result)
            {
                return NotFound();
            }
            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    [HttpGet("invitations/pending")]
    public async Task<ActionResult<IEnumerable<EventUserModel>>> GetPendingInvitations()
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        var invitations = await _eventService.GetPendingInvitationsForUserAsync(userId);
        return Ok(invitations);
    }

    // Gift Exchange Endpoints

    [HttpPost("{eventPublicId}/draw-names")]
    public async Task<ActionResult<EventModel>> DrawNames(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var eventModel = await _eventService.DrawNamesByPublicIdAsync(eventPublicId, userId);
            return Ok(eventModel);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }
    }

    [HttpPost("{eventPublicId}/reset-gift-exchange")]
    public async Task<ActionResult<EventModel>> ResetGiftExchange(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var eventModel = await _eventService.ResetGiftExchangeByPublicIdAsync(eventPublicId, userId);
            return Ok(eventModel);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{eventPublicId}/run-again")]
    public async Task<ActionResult<EventModel>> RunEventAgain(string eventPublicId, [FromBody] RunEventAgainRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            return Ok(await _eventService.RunEventAgainByPublicIdAsync(eventPublicId, request, userId));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("{eventPublicId}/past-exchanges")]
    public async Task<ActionResult<IReadOnlyList<PastExchangeOptionModel>>> GetPastExchangeOptions(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            return Ok(await _eventService.GetPastExchangeOptionsByPublicIdAsync(eventPublicId, userId));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ex.Message);
        }
    }

    [HttpPut("{eventPublicId}/avoid-past-pairings")]
    public async Task<ActionResult<PastExchangeOptionModel?>> SetAvoidedPastExchange(string eventPublicId, [FromBody] AvoidPastPairingsRequest request)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var selected = await _eventService.SetAvoidedPastExchangeByPublicIdAsync(eventPublicId, request.PreviousEventPublicId, userId);
            return selected is null ? NoContent() : Ok(selected);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{eventPublicId}/reveal-gift-exchange")]
    public async Task<ActionResult<EventModel>> RevealGiftExchange(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            return Ok(await _eventService.RevealGiftExchangeByPublicIdAsync(eventPublicId, userId));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("{eventPublicId}/revealed-pairings")]
    public async Task<ActionResult<IEnumerable<RevealedPairingModel>>> GetRevealedPairings(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            return Ok(await _eventService.GetRevealedPairingsByPublicIdAsync(eventPublicId, userId));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ex.Message);
        }
    }

    [HttpGet("{eventPublicId}/my-gift-exchange")]
    public async Task<ActionResult<GiftExchangeModel>> GetMyGiftExchange(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var giftExchange = await _eventService.GetMyGiftExchangeByPublicIdAsync(eventPublicId, userId);
            if (giftExchange == null)
            {
                return NotFound("No gift exchange assignment found.");
            }
            return Ok(giftExchange);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
    }

    [HttpPost("{eventPublicId}/my-gift-exchange/{assignmentPublicId}/open")]
    public async Task<ActionResult<GiftExchangeModel>> OpenGiftExchangeMatch(string eventPublicId, string assignmentPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            return Ok(await _eventService.OpenGiftExchangeMatchAsync(eventPublicId, assignmentPublicId, userId));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }

    [HttpGet("{eventPublicId}/pairing-rules")]
    public async Task<ActionResult<IEnumerable<CustomPairingRuleModel>>> GetPairingRules(string eventPublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var rules = await _eventService.GetPairingRulesByPublicIdAsync(eventPublicId, userId);
            return Ok(rules);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost("{eventPublicId}/pairing-rules")]
    public async Task<ActionResult<CustomPairingRuleModel>> AddPairingRule(string eventPublicId, [FromBody] CustomPairingRuleModel rule)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var createdRule = await _eventService.AddPairingRuleByPublicIdAsync(eventPublicId, rule, userId);
            return Ok(createdRule);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("pairing-rules/by-public-id/{rulePublicId}")]
    public async Task<IActionResult> RemovePairingRuleByPublicId(string rulePublicId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var result = await _eventService.RemovePairingRuleByPublicIdAsync(rulePublicId, userId);
            if (!result)
            {
                return NotFound();
            }
            return NoContent();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("pairing-rules/{ruleId}")]
    public async Task<IActionResult> RemovePairingRule(int ruleId)
    {
        var userId = await _userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }
        try
        {
            var result = await _eventService.RemovePairingRuleAsync(ruleId, userId);
            if (!result)
            {
                return NotFound();
            }
            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Forbid(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }
}