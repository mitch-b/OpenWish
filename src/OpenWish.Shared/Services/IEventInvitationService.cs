using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;

namespace OpenWish.Shared.Services;

/// <summary>
/// Service for inviting people to events and managing their invitations and private guest access.
/// Every operation authorizes the supplied user.
/// </summary>
public interface IEventInvitationService
{
    /// <summary>Sends an event invitation to an existing platform user by public event ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="inviterId">The user ID sending the invitation.</param>
    /// <param name="userId">The user ID to invite.</param>
    /// <returns>The event user model representing the invitation.</returns>
    Task<EventUserModel> InviteUserToEventByPublicIdAsync(string eventPublicId, string inviterId, string userId);

    /// <summary>Sends an event invitation to an email address by public event ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="inviterId">The user ID sending the invitation.</param>
    /// <param name="email">The email address to invite.</param>
    /// <returns>The event user model representing the pending invitation.</returns>
    Task<EventUserModel> InviteByEmailToEventByPublicIdAsync(string eventPublicId, string inviterId, string email);

    /// <summary>Lists all invitations for an event by its public ID, with access control.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="requestorId">The user ID requesting the list (must have permission).</param>
    /// <returns>Collection of event user models for all participants and invites.</returns>
    Task<IEnumerable<EventUserModel>> GetEventInvitationsByPublicIdAsync(string eventPublicId, string requestorId);

    /// <summary>Claims an event invitation by matching email to a newly registered user.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="userId">The newly registered user ID.</param>
    /// <param name="email">The email address used in the invitation (for verification).</param>
    /// <returns>The claimed event user model, or null if no matching invitation exists.</returns>
    /// <exception cref="KeyNotFoundException">The event is unavailable.</exception>
    Task<EventUserModel?> ClaimEventInvitationByEmailAsync(string eventPublicId, string userId, string? email);

    /// <summary>Accepts an event invitation by internal invitation ID, as carried by existing invitation notifications.</summary>
    /// <param name="eventUserId">The internal event user ID (invitation ID).</param>
    /// <param name="userId">The user ID accepting the invitation (must match the invite recipient).</param>
    /// <returns>True if the invitation was successfully accepted.</returns>
    Task<bool> AcceptEventInvitationAsync(int eventUserId, string userId);

    /// <summary>Accepts an event invitation by public ID.</summary>
    /// <param name="eventUserPublicId">The public event user identifier (invitation ID).</param>
    /// <param name="userId">The user ID accepting the invitation (must match the invite recipient).</param>
    /// <returns>True if the invitation was successfully accepted.</returns>
    Task<bool> AcceptEventInvitationByPublicIdAsync(string eventUserPublicId, string userId);

    /// <summary>Rejects an event invitation by internal invitation ID, as carried by existing invitation notifications.</summary>
    /// <param name="eventUserId">The internal event user ID (invitation ID).</param>
    /// <param name="userId">The user ID rejecting the invitation (must match the invite recipient).</param>
    /// <returns>True if the invitation was successfully rejected.</returns>
    Task<bool> RejectEventInvitationAsync(int eventUserId, string userId);

    /// <summary>Rejects an event invitation by public ID.</summary>
    /// <param name="eventUserPublicId">The public event user identifier (invitation ID).</param>
    /// <param name="userId">The user ID rejecting the invitation (must match the invite recipient).</param>
    /// <returns>True if the invitation was successfully rejected.</returns>
    Task<bool> RejectEventInvitationByPublicIdAsync(string eventUserPublicId, string userId);

    /// <summary>Cancels an event invitation by its public ID. The caller must be the event organizer.</summary>
    Task<bool> CancelEventInvitationByPublicIdAsync(string eventUserPublicId, string inviterId);

    /// <summary>Resends an event invitation by its public ID. The caller must be the event organizer.</summary>
    Task<bool> ResendEventInvitationByPublicIdAsync(string eventUserPublicId, string inviterId);

    /// <summary>Lists all pending invitations (not yet accepted or rejected) for a user.</summary>
    /// <param name="userId">The user ID to fetch pending invitations for.</param>
    /// <returns>Collection of event user models for pending invitations.</returns>
    Task<IEnumerable<EventUserModel>> GetPendingInvitationsForUserAsync(string userId);

    Task<bool> SendGuestAccessAsync(string eventPublicId, string participantPublicId, string ownerId);

    Task<bool> RevokeGuestAccessAsync(string eventPublicId, string participantPublicId, string ownerId);

    Task<bool> RemoveGuestParticipantAsync(string eventPublicId, string participantPublicId, string ownerId);

    /// <summary>Accepts a pending invitation on the invitee's behalf so the organizer can draw names. Organizer only; unavailable after the draw.</summary>
    Task<bool> AcceptInvitationForParticipantAsync(string eventPublicId, string participantPublicId, OrganizerAcceptInvitationRequest request, string ownerId);
}