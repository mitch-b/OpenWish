using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;

namespace OpenWish.Shared.Services;

/// <summary>
/// Service for managing events, their wishlists, and participants. Callers identify events by public ID;
/// every operation authorizes the supplied user.
/// </summary>
public interface IEventService
{
    /// <summary>Creates a new event owned by the specified user.</summary>
    /// <param name="evt">The event model containing name, description, and other details.</param>
    /// <param name="creatorId">The user ID of the event creator.</param>
    /// <returns>The created event model with generated public ID.</returns>
    Task<EventModel> CreateEventAsync(EventModel evt, string creatorId);

    /// <summary>Retrieves an event by its public ID, verifying the requestor is a participant.</summary>
    /// <param name="publicId">The public event identifier.</param>
    /// <param name="requestingUserId">The user ID requesting the event data.</param>
    /// <returns>The event model if the user is an event participant.</returns>
    Task<EventModel> GetEventByPublicIdAsync(string publicId, string requestingUserId);

    /// <summary>Lists all events associated with the specified user.</summary>
    /// <param name="userId">The user ID to fetch events for.</param>
    /// <returns>Collection of event models where the user is a participant or owner.</returns>
    Task<IEnumerable<EventModel>> GetUserEventsAsync(string userId);

    /// <summary>Updates an event by its public ID, verifying the requestor is the owner.</summary>
    /// <param name="publicId">The public event identifier.</param>
    /// <param name="evt">The updated event model.</param>
    /// <param name="requestorId">The user ID requesting the update (must be event owner).</param>
    /// <returns>The updated event model.</returns>
    Task<EventModel> UpdateEventByPublicIdAsync(string publicId, EventModel evt, string requestorId);

    /// <summary>Soft-deletes an event by its public ID.</summary>
    /// <param name="publicId">The public event identifier.</param>
    /// <param name="requestorId">The user ID requesting deletion (must be event owner).</param>
    Task DeleteEventByPublicIdAsync(string publicId, string requestorId);

    /// <summary>Creates a new undrawn event from an existing one, copying details, pending invitations, and pairing rules. Organizer only.</summary>
    Task<EventModel> RunEventAgainByPublicIdAsync(string eventPublicId, RunEventAgainRequest request, string ownerId);

    /// <summary>Adds a user to an event by its public ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="userId">The user ID to add to the event.</param>
    /// <param name="requestorId">The user ID requesting the action (must have permission).</param>
    /// <param name="role">The role to assign (e.g., "Participant", "Organizer").</param>
    /// <returns>True if the user was successfully added.</returns>
    Task<bool> AddUserToEventByPublicIdAsync(string eventPublicId, string userId, string requestorId, string role = "Participant");

    /// <summary>Removes a user from an event by its public ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="userId">The user ID to remove from the event.</param>
    /// <param name="requestorId">The user ID requesting the action (must have permission).</param>
    /// <returns>True if the user was successfully removed.</returns>
    Task<bool> RemoveUserFromEventByPublicIdAsync(string eventPublicId, string userId, string requestorId);

    /// <summary>Lists all wishlists associated with an event by its public ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="requestingUserId">Optional user ID for access-level filtering.</param>
    /// <returns>Collection of wishlist models linked to the event.</returns>
    Task<IEnumerable<WishlistModel>> GetEventWishlistsByPublicIdAsync(string eventPublicId, string? requestingUserId = null);

    /// <summary>Creates a new wishlist directly within an event by its public ID.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="wishlistModel">The wishlist model to create.</param>
    /// <param name="ownerId">The user ID of the wishlist owner.</param>
    /// <returns>The created wishlist model.</returns>
    Task<WishlistModel> CreateEventWishlistByPublicIdAsync(string eventPublicId, WishlistModel wishlistModel, string ownerId);

    /// <summary>Attaches an existing wishlist to an event by public IDs.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="userId">The user ID requesting the attachment (must have permission).</param>
    /// <returns>The attached wishlist model.</returns>
    Task<WishlistModel> AttachWishlistByPublicIdAsync(string eventPublicId, string wishlistPublicId, string userId);

    /// <summary>Removes a wishlist from an event by public IDs.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="wishlistPublicId">The public wishlist identifier.</param>
    /// <param name="userId">The user ID requesting the detachment (must have permission).</param>
    /// <returns>True if the wishlist was successfully detached.</returns>
    Task<bool> DetachWishlistByPublicIdAsync(string eventPublicId, string wishlistPublicId, string userId);

    /// <summary>Lists all items reserved by a user within an event, useful for shopping workflow.</summary>
    /// <param name="eventPublicId">The public event identifier.</param>
    /// <param name="userId">The user ID to fetch reservations for.</param>
    /// <returns>Collection of reserved items across event wishlists.</returns>
    Task<IEnumerable<EventReservedItemModel>> GetReservedItemsForUserByPublicIdAsync(string eventPublicId, string userId);
}