using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;

namespace OpenWish.Web.Client.Services;

public class EventHttpClientService(HttpClient httpClient) : IEventService
{
    public async Task<EventModel> CreateEventAsync(EventModel eventModel, string creatorId)
    {
        var response = await httpClient.PostAsJsonAsync("api/events", eventModel);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created event.");
    }

    public async Task<EventModel> GetEventAsync(int id)
    {
        return await httpClient.GetFromJsonAsync<EventModel>($"api/events/{id}")
            ?? throw new InvalidOperationException("Event not found.");
    }

    public async Task<IEnumerable<EventModel>> GetUserEventsAsync(string userId)
    {
        // Assuming the server uses the authenticated user, so userId may not be needed
        return await httpClient.GetFromJsonAsync<IEnumerable<EventModel>>("api/events")
            ?? Enumerable.Empty<EventModel>();
    }

    public async Task<EventModel> UpdateEventAsync(int id, EventModel eventModel, string requestorId)
    {
        var response = await httpClient.PutAsJsonAsync($"api/events/{id}", eventModel);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated event.");
    }

    public async Task DeleteEventAsync(int id, string requestorId)
    {
        var response = await httpClient.DeleteAsync($"api/events/{id}");
        response.EnsureSuccessStatusCode();
    }

    public async Task<bool> AddUserToEventAsync(int eventId, string userId, string requestorId, string role = "Participant")
    {
        var request = new AddUserToEventRequest { UserId = userId, Role = role };
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventId}/users", request);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> RemoveUserFromEventAsync(int eventId, string userId, string requestorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestorId);

        var response = await httpClient.DeleteAsync($"api/events/{eventId}/users/{userId}");
        return response.IsSuccessStatusCode;
    }

    public async Task<IEnumerable<WishlistModel>> GetEventWishlistsAsync(int eventId, string? requestingUserId = null)
    {
        _ = requestingUserId;
        return await httpClient.GetFromJsonAsync<IEnumerable<WishlistModel>>($"api/events/{eventId}/wishlists")
            ?? Enumerable.Empty<WishlistModel>();
    }

    public async Task<WishlistModel> CreateEventWishlistAsync(int eventId, WishlistModel wishlistModel, string ownerId)
    {
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventId}/wishlists", wishlistModel);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created wishlist.");
    }

    public async Task<WishlistModel> AttachWishlistAsync(int eventId, int wishlistId, string userId)
    {
        // Note: This method uses integer IDs but the API now expects PublicIds
        // This is kept for backwards compatibility with internal components
        // The actual API call will need to be updated when the component is refactored
        var request = new { WishlistId = wishlistId };
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventId}/wishlists/attach", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistModel>()
            ?? throw new InvalidOperationException("Unable to deserialize attached wishlist.");
    }

    public async Task<bool> DetachWishlistAsync(int eventId, int wishlistId, string userId)
    {
        var response = await httpClient.DeleteAsync($"api/events/{eventId}/wishlists/{wishlistId}");
        return response.IsSuccessStatusCode;
    }

    public async Task<EventUserModel> InviteUserToEventAsync(int eventId, string inviterId, string userId)
    {
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventId}/invitations/user/{userId}", new { });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventUserModel>()
            ?? throw new InvalidOperationException("Unable to deserialize invitation.");
    }

    public async Task<EventUserModel> InviteByEmailToEventAsync(int eventId, string inviterId, string email)
    {
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventId}/invitations/email", new { Email = email });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventUserModel>()
            ?? throw new InvalidOperationException("Unable to deserialize invitation.");
    }

    public async Task<IEnumerable<EventUserModel>> GetEventInvitationsAsync(int eventId)
    {
        return await httpClient.GetFromJsonAsync<IEnumerable<EventUserModel>>($"api/events/{eventId}/invitations")
            ?? Enumerable.Empty<EventUserModel>();
    }

    public async Task<EventUserModel?> ClaimEventInvitationByEmailAsync(string eventPublicId, string userId, string? email)
    {
        _ = userId;
        var request = new ClaimEventInviteRequest { Email = email };
        using var response = await httpClient.PostAsJsonAsync($"api/events/{eventPublicId}/invitations/claim", request);

        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new KeyNotFoundException("This event is no longer available.");
        }

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var message = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
                ? "Unable to claim this invitation."
                : message);
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventUserModel>();
    }

    public async Task<bool> AcceptEventInvitationAsync(int eventUserId, string userId)
    {
        var response = await httpClient.PostAsync($"api/events/invitations/{eventUserId}/accept", null);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> AcceptEventInvitationByPublicIdAsync(string eventUserPublicId, string userId)
    {
        var response = await httpClient.PostAsync(
            $"api/events/invitations/by-public-id/{eventUserPublicId}/accept",
            null);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> RejectEventInvitationAsync(int eventUserId, string userId)
    {
        var response = await httpClient.PostAsync($"api/events/invitations/{eventUserId}/reject", null);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> RejectEventInvitationByPublicIdAsync(string eventUserPublicId, string userId)
    {
        var response = await httpClient.PostAsync(
            $"api/events/invitations/by-public-id/{eventUserPublicId}/reject",
            null);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> CancelEventInvitationAsync(int eventUserId, string inviterId)
    {
        var response = await httpClient.DeleteAsync($"api/events/invitations/{eventUserId}");
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> ResendEventInvitationAsync(int eventUserId, string inviterId)
    {
        var response = await httpClient.PostAsync($"api/events/invitations/{eventUserId}/resend", null);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> CancelEventInvitationByPublicIdAsync(string eventUserPublicId, string inviterId)
    {
        var response = await httpClient.DeleteAsync(
            $"api/events/invitations/by-public-id/{Uri.EscapeDataString(eventUserPublicId)}");
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> ResendEventInvitationByPublicIdAsync(string eventUserPublicId, string inviterId)
    {
        var response = await httpClient.PostAsync(
            $"api/events/invitations/by-public-id/{Uri.EscapeDataString(eventUserPublicId)}/resend",
            null);
        return response.IsSuccessStatusCode;
    }

    public async Task<IEnumerable<EventUserModel>> GetPendingInvitationsForUserAsync(string userId)
    {
        // Server uses authenticated user, so userId parameter is not needed in the API call
        return await httpClient.GetFromJsonAsync<IEnumerable<EventUserModel>>("api/events/invitations/pending")
            ?? Enumerable.Empty<EventUserModel>();
    }

    // PublicId-based methods
    public async Task<EventModel> GetEventByPublicIdAsync(string publicId, string requestingUserId)
    {
        _ = requestingUserId;
        return await httpClient.GetFromJsonAsync<EventModel>($"api/events/{publicId}")
            ?? throw new InvalidOperationException("Event not found.");
    }

    public async Task<EventModel> UpdateEventByPublicIdAsync(string publicId, EventModel evt, string requestorId)
    {
        var response = await httpClient.PutAsJsonAsync($"api/events/{publicId}", evt);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventModel>()
            ?? throw new InvalidOperationException("Unable to deserialize updated event.");
    }

    public async Task DeleteEventByPublicIdAsync(string publicId, string requestorId)
    {
        var response = await httpClient.DeleteAsync($"api/events/{publicId}");
        response.EnsureSuccessStatusCode();
    }

    public async Task<bool> AddUserToEventByPublicIdAsync(
        string eventPublicId,
        string userId,
        string requestorId,
        string role = "Participant")
    {
        var request = new { UserId = userId, Role = role };
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventPublicId}/users", request);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> RemoveUserFromEventByPublicIdAsync(string eventPublicId, string userId, string requestorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestorId);

        var response = await httpClient.DeleteAsync($"api/events/{eventPublicId}/users/{userId}");
        return response.IsSuccessStatusCode;
    }

    public async Task<IEnumerable<WishlistModel>> GetEventWishlistsByPublicIdAsync(string eventPublicId, string? requestingUserId = null)
    {
        _ = requestingUserId;
        return await httpClient.GetFromJsonAsync<IEnumerable<WishlistModel>>($"api/events/{eventPublicId}/wishlists")
            ?? Enumerable.Empty<WishlistModel>();
    }

    public async Task<WishlistModel> CreateEventWishlistByPublicIdAsync(string eventPublicId, WishlistModel wishlistModel, string ownerId)
    {
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventPublicId}/wishlists", wishlistModel);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistModel>()
            ?? throw new InvalidOperationException("Unable to deserialize created wishlist.");
    }

    public async Task<WishlistModel> AttachWishlistByPublicIdAsync(string eventPublicId, string wishlistPublicId, string userId)
    {
        var request = new { WishlistPublicId = wishlistPublicId };
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventPublicId}/wishlists/attach", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WishlistModel>()
            ?? throw new InvalidOperationException("Unable to deserialize attached wishlist.");
    }

    public async Task<bool> DetachWishlistByPublicIdAsync(string eventPublicId, string wishlistPublicId, string userId)
    {
        var response = await httpClient.DeleteAsync($"api/events/{eventPublicId}/wishlists/{wishlistPublicId}");
        return response.IsSuccessStatusCode;
    }

    public async Task<IEnumerable<EventReservedItemModel>> GetReservedItemsForUserByPublicIdAsync(string eventPublicId, string userId)
    {
        var items = await httpClient.GetFromJsonAsync<IEnumerable<EventReservedItemModel>>($"api/events/{eventPublicId}/reservations/mine");
        return items ?? Enumerable.Empty<EventReservedItemModel>();
    }

    public async Task<EventUserModel> InviteUserToEventByPublicIdAsync(string eventPublicId, string inviterId, string userId)
    {
        var response = await httpClient.PostAsync($"api/events/{eventPublicId}/invitations/user/{userId}", null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventUserModel>()
            ?? throw new InvalidOperationException("Unable to deserialize invitation.");
    }

    public async Task<EventUserModel> InviteByEmailToEventByPublicIdAsync(string eventPublicId, string inviterId, string email)
    {
        var request = new { Email = email };
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventPublicId}/invitations/email", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventUserModel>()
            ?? throw new InvalidOperationException("Unable to deserialize invitation.");
    }

    public async Task<IEnumerable<EventUserModel>> GetEventInvitationsByPublicIdAsync(string eventPublicId, string requestorId)
    {
        return await httpClient.GetFromJsonAsync<IEnumerable<EventUserModel>>($"api/events/{eventPublicId}/invitations")
            ?? Enumerable.Empty<EventUserModel>();
    }

    // Gift Exchange methods
    public async Task<EventModel> DrawNamesAsync(int eventId, string ownerId)
    {
        throw new NotImplementedException("Use DrawNamesByPublicIdAsync instead");
    }

    public async Task<EventModel> DrawNamesByPublicIdAsync(string eventPublicId, string ownerId)
    {
        var response = await httpClient.PostAsync($"api/events/{eventPublicId}/draw-names", null);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var message = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
                ? "Names couldn't be drawn."
                : message);
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventModel>()
            ?? throw new InvalidOperationException("Unable to deserialize event.");
    }

    public async Task<EventModel> ResetGiftExchangeAsync(int eventId, string ownerId)
    {
        throw new NotImplementedException("Use ResetGiftExchangeByPublicIdAsync instead");
    }

    public async Task<EventModel> ResetGiftExchangeByPublicIdAsync(string eventPublicId, string ownerId)
    {
        var response = await httpClient.PostAsync($"api/events/{eventPublicId}/reset-gift-exchange", null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventModel>()
            ?? throw new InvalidOperationException("Unable to deserialize event.");
    }

    public async Task<EventModel> RunEventAgainByPublicIdAsync(string eventPublicId, RunEventAgainRequest request, string ownerId)
    {
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventPublicId}/run-again", request);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var message = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
                ? "Unable to run this event again."
                : message);
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventModel>()
            ?? throw new InvalidOperationException("Unable to deserialize event.");
    }

    public async Task<EventModel> RevealGiftExchangeByPublicIdAsync(string eventPublicId, string ownerId)
    {
        var response = await httpClient.PostAsync($"api/events/{eventPublicId}/reveal-gift-exchange", null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventModel>()
            ?? throw new InvalidOperationException("Unable to deserialize event.");
    }

    public async Task<IEnumerable<RevealedPairingModel>> GetRevealedPairingsByPublicIdAsync(string eventPublicId, string userId)
    {
        return await httpClient.GetFromJsonAsync<IEnumerable<RevealedPairingModel>>($"api/events/{eventPublicId}/revealed-pairings")
            ?? [];
    }

    public async Task<GiftExchangeModel?> GetMyGiftExchangeAsync(int eventId, string userId)
    {
        throw new NotImplementedException("Use GetMyGiftExchangeByPublicIdAsync instead");
    }

    public async Task<GiftExchangeModel?> GetMyGiftExchangeByPublicIdAsync(string eventPublicId, string userId)
    {
        var response = await httpClient.GetAsync($"api/events/{eventPublicId}/my-gift-exchange");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<GiftExchangeModel>();
    }

    public async Task<IEnumerable<CustomPairingRuleModel>> GetPairingRulesAsync(int eventId)
    {
        throw new NotImplementedException("Use GetPairingRulesByPublicIdAsync instead");
    }

    public async Task<GiftExchangeModel> OpenGiftExchangeMatchAsync(string eventPublicId, string assignmentPublicId, string userId)
    {
        var response = await httpClient.PostAsync($"api/events/{eventPublicId}/my-gift-exchange/{assignmentPublicId}/open", null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<GiftExchangeModel>()
            ?? throw new InvalidOperationException("Unable to deserialize your gift exchange match.");
    }

    public async Task<IReadOnlyList<PastExchangeOptionModel>> GetPastExchangeOptionsByPublicIdAsync(string eventPublicId, string ownerId)
    {
        return await httpClient.GetFromJsonAsync<List<PastExchangeOptionModel>>($"api/events/{eventPublicId}/past-exchanges")
            ?? [];
    }

    public async Task<PastExchangeOptionModel?> SetAvoidedPastExchangeByPublicIdAsync(string eventPublicId, string? previousEventPublicId, string ownerId)
    {
        var response = await httpClient.PutAsJsonAsync(
            $"api/events/{eventPublicId}/avoid-past-pairings",
            new AvoidPastPairingsRequest { PreviousEventPublicId = previousEventPublicId });
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var message = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
                ? "Unable to update past matches."
                : message);
        }

        response.EnsureSuccessStatusCode();
        return response.StatusCode == HttpStatusCode.NoContent
            ? null
            : await response.Content.ReadFromJsonAsync<PastExchangeOptionModel>();
    }

    public async Task<IEnumerable<CustomPairingRuleModel>> GetPairingRulesByPublicIdAsync(string eventPublicId, string requestorId)
    {
        return await httpClient.GetFromJsonAsync<IEnumerable<CustomPairingRuleModel>>($"api/events/{eventPublicId}/pairing-rules")
            ?? Enumerable.Empty<CustomPairingRuleModel>();
    }

    public async Task<CustomPairingRuleModel> AddPairingRuleAsync(int eventId, CustomPairingRuleModel rule, string ownerId)
    {
        throw new NotImplementedException("Use AddPairingRuleByPublicIdAsync instead");
    }

    public async Task<CustomPairingRuleModel> AddPairingRuleByPublicIdAsync(string eventPublicId, CustomPairingRuleModel rule, string ownerId)
    {
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventPublicId}/pairing-rules", rule);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CustomPairingRuleModel>()
            ?? throw new InvalidOperationException("Unable to deserialize pairing rule.");
    }

    public async Task<bool> RemovePairingRuleAsync(int ruleId, string ownerId)
    {
        var response = await httpClient.DeleteAsync($"api/events/pairing-rules/{ruleId}");
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> RemovePairingRuleByPublicIdAsync(string rulePublicId, string ownerId)
    {
        var response = await httpClient.DeleteAsync(
            $"api/events/pairing-rules/by-public-id/{Uri.EscapeDataString(rulePublicId)}");
        return response.IsSuccessStatusCode;
    }
    public async Task<bool> SendGuestAccessAsync(string eventPublicId, string participantPublicId, string ownerId)
    {
        var response = await httpClient.PostAsync($"api/events/{eventPublicId}/invitations/{participantPublicId}/guest-access/send", null);
        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<bool> RevokeGuestAccessAsync(string eventPublicId, string participantPublicId, string ownerId)
    {
        var response = await httpClient.PostAsync($"api/events/{eventPublicId}/invitations/{participantPublicId}/guest-access/revoke", null);
        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<bool> AcceptInvitationForParticipantAsync(string eventPublicId, string participantPublicId, OrganizerAcceptInvitationRequest request, string ownerId)
    {
        var response = await httpClient.PostAsJsonAsync($"api/events/{eventPublicId}/invitations/{participantPublicId}/accept", request);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var message = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
                ? "Unable to accept this invitation."
                : message);
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<bool> RemoveGuestParticipantAsync(string eventPublicId, string participantPublicId, string ownerId)
    {
        var response = await httpClient.PostAsync($"api/events/{eventPublicId}/invitations/{participantPublicId}/guest-access/remove", null);
        response.EnsureSuccessStatusCode();
        return true;
    }
}