using OpenWish.Shared.Models;

namespace OpenWish.Shared.Services;

/// <summary>
/// Service for drawing, resetting, revealing, and constraining gift exchange matches for an event.
/// Every operation authorizes the supplied user.
/// </summary>
public interface IGiftExchangeService
{
    /// <summary>Draws gift exchange pairings for an event by its public ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="ownerId">The user ID requesting the draw (must be event owner).</param>
    /// <returns>The event model with updated gift exchange pairings.</returns>
    Task<EventModel> DrawNamesByPublicIdAsync(string eventPublicId, string ownerId);

    /// <summary>Clears all gift exchange pairings for an event by its public ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="ownerId">The user ID requesting the reset (must be event owner).</param>
    /// <returns>The event model with cleared gift exchange data.</returns>
    Task<EventModel> ResetGiftExchangeByPublicIdAsync(string eventPublicId, string ownerId);

    /// <summary>
    /// Lets the organizer share who drew whom with the group once the occasion date has passed.
    /// Revealing is permanent: the exchange can no longer be reset.
    /// </summary>
    Task<EventModel> RevealGiftExchangeByPublicIdAsync(string eventPublicId, string ownerId);

    /// <summary>Gets who drew whom for a member of the event; empty until the organizer reveals the exchange.</summary>
    Task<IEnumerable<RevealedPairingModel>> GetRevealedPairingsByPublicIdAsync(string eventPublicId, string userId);

    /// <summary>Retrieves the current user's gift exchange assignment by public event ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="userId">The user ID requesting their assignment.</param>
    /// <returns>The gift exchange model with recipient info, or null if exchange not yet drawn or user not assigned.</returns>
    Task<GiftExchangeModel?> GetMyGiftExchangeByPublicIdAsync(string eventPublicId, string userId);

    Task<GiftExchangeModel> OpenGiftExchangeMatchAsync(string eventPublicId, string assignmentPublicId, string userId);

    /// <summary>Lists the organizer's other drawn gift exchanges whose matches this event's draw can avoid. Organizer only.</summary>
    Task<IReadOnlyList<PastExchangeOptionModel>> GetPastExchangeOptionsByPublicIdAsync(string eventPublicId, string ownerId);

    /// <summary>Chooses the past exchange whose matches the next draw must not repeat, or clears it with null. Organizer only; unavailable after the draw.</summary>
    Task<PastExchangeOptionModel?> SetAvoidedPastExchangeByPublicIdAsync(string eventPublicId, string? previousEventPublicId, string ownerId);

    /// <summary>Lists all custom pairing rules configured for an event by its public ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="requestorId">The user ID requesting the rules (must have permission).</param>
    /// <returns>Collection of pairing rule models used to constrain gift exchange draws.</returns>
    Task<IEnumerable<CustomPairingRuleModel>> GetPairingRulesByPublicIdAsync(string eventPublicId, string requestorId);

    /// <summary>Adds a constraint rule to prevent certain pairings in a gift exchange by public event ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="rule">The pairing rule model (e.g., prevent user A from buying for user B).</param>
    /// <param name="ownerId">The user ID adding the rule (must be event owner).</param>
    /// <returns>The created pairing rule model.</returns>
    Task<CustomPairingRuleModel> AddPairingRuleByPublicIdAsync(string eventPublicId, CustomPairingRuleModel rule, string ownerId);

    /// <summary>Removes a pairing rule by its public ID. The caller must be the event organizer.</summary>
    Task<bool> RemovePairingRuleByPublicIdAsync(string rulePublicId, string ownerId);
}