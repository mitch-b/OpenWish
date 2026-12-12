using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenWish.Application.Converters;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services;

public class EventService(
    IServiceScopeFactory scopeFactory,
    INotificationService notificationService,
    IAppEmailSender emailSender,
    IOptions<OpenWishSettings> openWishSettings,
    ILogger<EventService> logger) : IEventService
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly INotificationService _notificationService = notificationService;
    private readonly IAppEmailSender _emailSender = emailSender;
    private readonly string? _baseUri = openWishSettings.Value.BaseUri;
    private readonly string _defaultCurrency = Currencies.Normalize(openWishSettings.Value.DefaultCurrency) ?? Currencies.Legacy;
    private readonly ILogger<EventService> _logger = logger;

    public async Task<bool> SendGuestAccessAsync(string eventPublicId, string participantPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (!await context.EventUsers.AnyAsync(p => p.PublicId == participantPublicId && p.Event!.PublicId == eventPublicId && !p.Deleted))
        {
            throw new KeyNotFoundException("This invitation is no longer available.");
        }
        await scope.ServiceProvider.GetRequiredService<GuestEventService>().SendAccessAsync(participantPublicId, ownerId);
        return true;
    }

    public async Task<bool> RevokeGuestAccessAsync(string eventPublicId, string participantPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<GuestEventService>().RevokeAccessAsync(eventPublicId, participantPublicId, ownerId);
        return true;
    }

    public async Task<bool> RemoveGuestParticipantAsync(string eventPublicId, string participantPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<GuestEventService>().RevokeAccessAsync(eventPublicId, participantPublicId, ownerId, removeParticipant: true);
        return true;
    }

    public async Task<bool> AcceptInvitationForParticipantAsync(string eventPublicId, string participantPublicId, OrganizerAcceptInvitationRequest request, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventId = await context.EventUsers
            .Where(p => p.PublicId == participantPublicId && p.Event!.PublicId == eventPublicId && !p.Deleted && !p.Event.Deleted)
            .Select(p => (int?)p.EventId)
            .SingleOrDefaultAsync()
            ?? throw new KeyNotFoundException("This invitation is no longer available.");

        await using var transaction = await LockEventRowAsync(context, eventId);
        var participant = await context.EventUsers
            .Include(p => p.Event!).ThenInclude(e => e.CreatedBy)
            .Include(p => p.User)
            .SingleOrDefaultAsync(p => p.PublicId == participantPublicId && p.EventId == eventId && !p.Deleted)
            ?? throw new KeyNotFoundException("This invitation is no longer available.");
        var eventEntity = participant.Event!;
        if (!IsEventOwner(eventEntity, ownerId))
        {
            throw new UnauthorizedAccessException("Only the organizer can accept invitations for others.");
        }
        if (eventEntity.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("Names have already been drawn. Reset the gift exchange before adding people.");
        }
        if (IsInvitationInState(participant, "Accepted", isAccepted: true))
        {
            return true;
        }
        if (!string.Equals(participant.Status, "Pending", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("This person declined the invitation. Send a new invitation if they changed their mind.");
        }

        if (participant.UserId is null)
        {
            var name = request.DisplayName?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name.Contains('@') || name.Any(char.IsControl))
            {
                throw new ArgumentException("Enter a display name of 1 to 80 characters, not an email address.");
            }
            participant.GuestDisplayName = name;
        }

        participant.Status = "Accepted";
        participant.IsAccepted = true;
        participant.UpdatedOn = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        if (participant.UserId is not null)
        {
            try
            {
                await _notificationService.CreateNotificationAsync(
                    ownerId,
                    participant.UserId,
                    "Added to event",
                    $"{eventEntity.CreatedBy?.UserName ?? "The organizer"} added you to {eventEntity.Name}.",
                    "EventInviteAccept",
                    new NotificationActionModel
                    {
                        Type = "EventInvitationResponse",
                        NavigateTo = $"/events/{eventEntity.PublicId}"
                    },
                    new NotificationText("EventAdded", eventEntity.CreatedBy?.UserName ?? "The organizer", eventEntity.Name));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not notify participant {ParticipantId} about organizer acceptance.", participant.PublicId);
            }
        }

        return true;
    }

    private static bool IsEventOwner(Event eventEntity, string userId) =>
        string.Equals(eventEntity.CreatedBy?.Id, userId, StringComparison.Ordinal);

    private static bool IsEventMember(Event eventEntity, string userId)
    {
        if (IsEventOwner(eventEntity, userId))
        {
            return true;
        }

        return eventEntity.EventUsers.Any(eu =>
            !eu.Deleted &&
            eu.Status == "Accepted" &&
            string.Equals(eu.UserId, userId, StringComparison.Ordinal));
    }

    private static bool IsPendingInvitee(Event eventEntity, string userId) =>
        eventEntity.EventUsers.Any(eu =>
            !eu.Deleted &&
            eu.Status == "Pending" &&
            string.Equals(eu.UserId, userId, StringComparison.Ordinal));

    private static string NormalizeGiftExchangeStyle(string? giftExchangeStyle)
    {
        if (string.IsNullOrWhiteSpace(giftExchangeStyle))
        {
            return "GiftExchange";
        }

        return giftExchangeStyle switch
        {
            "GiftExchange" or "SecretSanta" => giftExchangeStyle,
            _ => throw new ArgumentException("Gift exchange style must be GiftExchange or SecretSanta.", nameof(giftExchangeStyle))
        };
    }

    private static void FilterGiftExchangeVisibility(EventModel eventModel, string? requestingUserId)
    {
        if (!eventModel.IsGiftExchange || eventModel.GiftExchanges is null || eventModel.GiftExchanges.Count == 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(requestingUserId))
        {
            eventModel.GiftExchanges = new List<GiftExchangeModel>();
            return;
        }

        if (string.Equals(eventModel.CreatedBy?.Id, requestingUserId, StringComparison.Ordinal))
        {
            return;
        }

        var assignment = eventModel.GiftExchanges
            .FirstOrDefault(ge => string.Equals(ge.GiverId, requestingUserId, StringComparison.Ordinal));

        eventModel.GiftExchanges = assignment != null
            ? new List<GiftExchangeModel> { assignment }
            : new List<GiftExchangeModel>();
    }

    private static void FilterWishlistVisibility(ICollection<WishlistModel>? wishlists, string? requestingUserId)
    {
        if (wishlists is null || wishlists.Count == 0)
        {
            return;
        }

        foreach (var wishlist in wishlists)
        {
            if (wishlist.Items is null || wishlist.Items.Count == 0)
            {
                continue;
            }

            var isOwner = !string.IsNullOrEmpty(requestingUserId) &&
                         !string.IsNullOrEmpty(wishlist.OwnerId) &&
                         string.Equals(wishlist.OwnerId, requestingUserId, StringComparison.Ordinal);

            var filteredItems = wishlist.Items
                .Where(item => ShouldIncludeWishlistItem(item, isOwner))
                .ToList();

            if (filteredItems.Count != wishlist.Items.Count)
            {
                wishlist.Items = filteredItems;
            }
        }
    }

    private static bool ShouldIncludeWishlistItem(WishlistItemModel item, bool isOwner) =>
        item.ReceivedOn is null &&
        item.ArchivedOn is null &&
        (!item.IsPrivate || isOwner) &&
        (!item.IsHiddenFromOwner || !isOwner);

    public async Task<EventModel> CreateEventAsync(EventModel eventModel, string creatorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var creator = await context.Users.FindAsync(creatorId)
                ?? throw new KeyNotFoundException($"User with id {creatorId} not found");

        eventModel.GiftExchangeStyle = NormalizeGiftExchangeStyle(eventModel.GiftExchangeStyle);
        // Gift-exchange invitees choose between an account and private no-account access.
        eventModel.AllowGuestParticipants = eventModel.IsGiftExchange && eventModel.AllowGuestParticipants != false;
        var eventEntity = eventModel.ToEntity(creator);
        eventEntity.BudgetCurrency = Currencies.Save(eventModel.Budget, eventModel.BudgetCurrency, _defaultCurrency);
        eventEntity.CreatedOn = DateTimeOffset.UtcNow;

        context.Events.Add(eventEntity);
        await context.SaveChangesAsync();

        var resultModel = eventEntity.ToModel();
        return resultModel;
    }

    public async Task<EventModel> GetEventAsync(int id)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .AsNoTracking()
                    .Include(e => e.CreatedBy)
                    .Include(e => e.EventUsers)
                        .ThenInclude(eu => eu.User)
                    .Include(e => e.EventWishlists
                        .Where(w => !w.Deleted && !w.IsArchived && !w.IsPrivate))
                        .ThenInclude(ew => ew.Owner)
                    .Include(e => e.GiftExchanges)
                        .ThenInclude(ge => ge.Receiver)
                    .Include(e => e.GiftExchanges)
                        .ThenInclude(ge => ge.ReceiverParticipant)
                    .FirstOrDefaultAsync(e => e.Id == id && !e.Deleted);

        if (eventEntity == null)
        {
            throw new KeyNotFoundException($"Event with id {id} not found");
        }

        var eventModel = eventEntity.ToModel();
        return eventModel;
    }

    public async Task<IEnumerable<EventModel>> GetUserEventsAsync(string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntities = await context.Events
            .AsNoTracking()
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
                .ThenInclude(eu => eu.User)
            .Include(e => e.EventWishlists
                .Where(w => !w.Deleted && !w.IsArchived && !w.IsPrivate))
                .ThenInclude(ew => ew.Owner)
            .Include(e => e.EventWishlists
                .Where(w => !w.Deleted && !w.IsArchived && !w.IsPrivate))
                .ThenInclude(ew => ew.Items.Where(i => !i.Deleted))
            .Where(e => !e.Deleted &&
                (e.CreatedBy.Id == userId ||
                 e.EventUsers.Any(eu =>
                     !eu.Deleted &&
                     eu.Status == "Accepted" &&
                     eu.UserId == userId)))
            .OrderBy(e => e.Date)
            .ToListAsync();

        var eventModels = eventEntities.Select(entity => entity.ToModel()).ToList();

        foreach (var eventModel in eventModels)
        {
            FilterGiftExchangeVisibility(eventModel, userId);
            FilterWishlistVisibility(eventModel.EventWishlists, userId);
            var eventEntity = eventEntities.First(e => e.Id == eventModel.Id);
            RemoveParticipantEmails(eventModel, IsEventOwner(eventEntity, userId));
        }

        return eventModels;
    }

    public async Task<IEnumerable<WishlistModel>> GetEventWishlistsAsync(int eventId, string? requestingUserId = null)
    {
        if (string.IsNullOrWhiteSpace(requestingUserId))
        {
            throw new UnauthorizedAccessException("You must be part of this event to view its wishlists.");
        }

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .AsNoTracking()
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with id {eventId} not found");

        if (!IsEventMember(eventEntity, requestingUserId))
        {
            throw new UnauthorizedAccessException("You must be part of this event to view its wishlists.");
        }

        var wishlistEntities = await context.Wishlists
            .AsNoTracking()
            .Where(w => w.EventId == eventId && !w.Deleted && !w.IsArchived && !w.IsPrivate)
            .Include(w => w.Owner)
            .Include(w => w.Items.Where(i => !i.Deleted))
            .OrderBy(w => w.Name)
            .ToListAsync();

        var wishlistModels = wishlistEntities.Select(entity => entity.ToModel()).ToList();
        FilterWishlistVisibility(wishlistModels, requestingUserId);
        RemoveWishlistOwnerEmails(wishlistModels, IsEventOwner(eventEntity, requestingUserId));

        return wishlistModels;
    }

    public async Task<WishlistModel> CreateEventWishlistAsync(int eventId, WishlistModel wishlistModel, string ownerId)
    {
        if (wishlistModel.IsPrivate)
        {
            throw new InvalidOperationException("Private wishlists cannot be shared with an event.");
        }

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with id {eventId} not found");

        if (!IsEventMember(eventEntity, ownerId))
        {
            throw new UnauthorizedAccessException("You must be part of this event to create a wishlist.");
        }

        var wishlistService = scope.ServiceProvider.GetRequiredService<IWishlistService>();
        wishlistModel.EventId = eventId;

        return await wishlistService.CreateWishlistAsync(wishlistModel, ownerId);
    }

    public async Task<WishlistModel> AttachWishlistAsync(int eventId, int wishlistId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with id {eventId} not found");

        var wishlist = await context.Wishlists
            .Include(w => w.Owner)
            .Include(w => w.Items.Where(i => !i.Deleted))
            .FirstOrDefaultAsync(w => w.Id == wishlistId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist {wishlistId} not found");

        if (wishlist.IsPrivate)
        {
            throw new InvalidOperationException("Private wishlists cannot be shared with an event.");
        }

        if (wishlist.EventId.HasValue && wishlist.EventId != eventId)
        {
            throw new InvalidOperationException("Wishlist is already attached to another event.");
        }

        if (!IsEventMember(eventEntity, userId))
        {
            throw new UnauthorizedAccessException("You must be part of this event to attach a wishlist.");
        }

        if (string.IsNullOrEmpty(wishlist.OwnerId))
        {
            throw new InvalidOperationException("Wishlist must have an owner before being attached to an event.");
        }

        if (!IsEventMember(eventEntity, wishlist.OwnerId))
        {
            throw new InvalidOperationException("Wishlist owner must be part of the event.");
        }

        var isWishlistOwner = string.Equals(wishlist.OwnerId, userId, StringComparison.Ordinal);

        if (!isWishlistOwner && !IsEventOwner(eventEntity, userId))
        {
            throw new UnauthorizedAccessException("Only the wishlist owner or event owner can attach this wishlist.");
        }

        wishlist.EventId = eventId;
        wishlist.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();

        return wishlist.ToModel();
    }

    public async Task<bool> DetachWishlistAsync(int eventId, int wishlistId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted);

        if (eventEntity == null)
        {
            return false;
        }

        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.Id == wishlistId && !w.Deleted);

        if (wishlist == null || wishlist.EventId != eventId)
        {
            return false;
        }

        var isWishlistOwner = string.Equals(wishlist.OwnerId, userId, StringComparison.Ordinal);

        if (!isWishlistOwner && !IsEventOwner(eventEntity, userId))
        {
            throw new UnauthorizedAccessException("Only the wishlist owner or event owner can detach this wishlist.");
        }

        wishlist.EventId = null;
        wishlist.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<EventModel> UpdateEventAsync(int id, EventModel eventModel, string requestorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await LockEventRowAsync(context, id);
        var existingEvent = await context.Events
            .Include(e => e.CreatedBy)
            .FirstOrDefaultAsync(e => e.Id == id && !e.Deleted)
                ?? throw new KeyNotFoundException($"Event with id {id} not found");

        ValidateEventCreatorPermission(existingEvent, requestorId);
        if (existingEvent.NamesDrawnOn.HasValue &&
            existingEvent.IsGiftExchange != eventModel.IsGiftExchange)
        {
            throw new InvalidOperationException("Reset the gift exchange before changing the event type.");
        }

        eventModel.GiftExchangeStyle = eventModel.GiftExchangeStyle is null
            ? existingEvent.GiftExchangeStyle
            : NormalizeGiftExchangeStyle(eventModel.GiftExchangeStyle);
        eventModel.UseGiftBoxReveal ??= existingEvent.UseGiftBoxReveal;
        if (!existingEvent.IsGiftExchange && eventModel.IsGiftExchange)
        {
            // A celebration becoming an exchange gets the same invitee choice as a new exchange.
            eventModel.AllowGuestParticipants = eventModel.AllowGuestParticipants != false;
        }
        eventModel.AllowGuestParticipants ??= existingEvent.AllowGuestParticipants;
        if (!eventModel.IsGiftExchange)
        {
            eventModel.AllowGuestParticipants = false;
        }
        if (existingEvent.AllowGuestParticipants && eventModel.AllowGuestParticipants == false)
        {
            var guests = await context.EventUsers.Where(p => p.EventId == id && p.UserId == null).ToListAsync();
            foreach (var guest in guests)
            {
                guest.GuestTokenHash = null;
                guest.GuestAccessExpiresOn = null;
                guest.GuestEmailSentOn = null;
            }
        }
        existingEvent.BudgetCurrency = Currencies.Save(eventModel.Budget, eventModel.BudgetCurrency,
            existingEvent.Budget.HasValue ? Currencies.Stored(existingEvent.BudgetCurrency) : _defaultCurrency);
        eventModel.ApplyTo(existingEvent);
        existingEvent.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        var updatedModel = existingEvent.ToModel();
        return updatedModel;
    }

    public async Task DeleteEventAsync(int id, string requestorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
                .Include(e => e.CreatedBy)
                .Include(e => e.EventWishlists)
                .FirstOrDefaultAsync(e => e.Id == id && !e.Deleted)
                ?? throw new KeyNotFoundException($"Event with id {id} not found");

        ValidateEventCreatorPermission(eventEntity, requestorId);
        eventEntity.Deleted = true;
        eventEntity.UpdatedOn = DateTimeOffset.UtcNow;

        foreach (var wishlist in eventEntity.EventWishlists.Where(w => !w.Deleted))
        {
            wishlist.EventId = null;
            wishlist.UpdatedOn = DateTimeOffset.UtcNow;
        }

        await context.SaveChangesAsync();
    }

    public async Task<bool> AddUserToEventAsync(int eventId, string userId, string requestorId, string role = "Participant")
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted);

        if (eventEntity == null)
        {
            return false;
        }

        ValidateEventCreatorPermission(eventEntity, requestorId);

        var user = await context.Users.FindAsync(userId);
        if (user == null)
        {
            return false;
        }

        var eventUser = eventEntity.EventUsers.FirstOrDefault(eu =>
            !eu.Deleted &&
            string.Equals(eu.UserId, userId, StringComparison.Ordinal));

        if (eventUser == null)
        {
            eventEntity.EventUsers.Add(new EventUser
            {
                EventId = eventId,
                UserId = userId,
                Role = role,
                Status = "Accepted",
                IsAccepted = true,
                InvitationDate = DateTimeOffset.UtcNow
            });
        }
        else
        {
            eventUser.Role = role;
            eventUser.Status = "Accepted";
            eventUser.IsAccepted = true;
            eventUser.UpdatedOn = DateTimeOffset.UtcNow;
        }

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> RemoveUserFromEventAsync(int eventId, string userId, string requestorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestorId);

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventUser = await context.EventUsers
            .Include(eu => eu.Event)
                .ThenInclude(e => e.CreatedBy)
            .FirstOrDefaultAsync(eu =>
                eu.EventId == eventId &&
                eu.UserId == userId &&
                !eu.Deleted);

        if (eventUser?.Event == null)
        {
            return false;
        }

        ValidateEventCreatorPermission(eventUser.Event, requestorId);
        if (eventUser.Event.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("Reset the gift exchange before removing an accepted participant.");
        }

        var wishlists = await context.Wishlists
                .Where(w => w.EventId == eventId && w.OwnerId == userId && !w.Deleted)
                .ToListAsync();

        context.EventUsers.Remove(eventUser);

        foreach (var wishlist in wishlists)
        {
            wishlist.EventId = null;
            wishlist.UpdatedOn = DateTimeOffset.UtcNow;
        }

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<EventUserModel> InviteUserToEventAsync(int eventId, string inviterId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .FirstOrDefaultAsync(e => e.Id == eventId);

        if (eventEntity == null)
        {
            throw new KeyNotFoundException($"Event with id {eventId} not found");
        }

        // Verify inviter is the event creator or has permission
        ValidateEventCreatorPermission(eventEntity, inviterId);

        var user = await context.Users.FindAsync(userId);
        if (user == null)
        {
            throw new KeyNotFoundException($"User with id {userId} not found");
        }

        // Check if invitation already exists
        var existingInvite = await context.EventUsers
            .AsNoTracking()
                    .FirstOrDefaultAsync(eu => eu.EventId == eventId && eu.UserId == userId && !eu.Deleted);

        if (existingInvite != null)
        {
            throw new InvalidOperationException("User is already invited to this event");
        }

        var eventUser = new EventUser
        {
            EventId = eventId,
            UserId = userId,
            InvitationDate = DateTimeOffset.UtcNow,
            Status = "Pending",
            IsAccepted = false,
            Role = "Participant",
            CreatedOn = DateTimeOffset.UtcNow,
            UpdatedOn = DateTimeOffset.UtcNow
        };

        context.EventUsers.Add(eventUser);
        await context.SaveChangesAsync();

        // Send notification
        await _notificationService.CreateNotificationAsync(
            inviterId,
            userId,
            "Event Invitation",
            $"You've been invited to the event: {eventEntity.Name}",
            "EventInvite",
            BuildEventInvitationAction(eventEntity.PublicId, eventUser.Id),
            new NotificationText("EventInvitation", eventEntity.Name));

        // Send email notification
        var inviter = await context.Users.FindAsync(inviterId);
        var baseUri = _baseUri?.TrimEnd('/') ?? "";
        var inviteLink = $"{baseUri}/events/{eventEntity.PublicId}";
        await _emailSender.SendEventInviteEmailAsync(
            user.Email ?? string.Empty,
            inviter?.UserName ?? inviter?.Email ?? "Someone",
            eventEntity.Name,
            inviteLink);

        return eventUser.ToModel();
    }

    public async Task<EventUserModel> InviteByEmailToEventAsync(int eventId, string inviterId, string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new InvalidOperationException("Enter an email address to send an invitation.");
        }
        email = email.Trim();
        var normalizedEmail = email.ToUpperInvariant();

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
                .Include(e => e.CreatedBy)
                .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted);

        if (eventEntity == null)
        {
            throw new KeyNotFoundException($"Event with id {eventId} not found");
        }

        // Verify inviter is the event creator
        ValidateEventCreatorPermission(eventEntity, inviterId);

        // Check if user with this email exists
        var existingUser = await context.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail);
        if (existingUser != null)
        {
            // User exists, send regular invitation
            return await InviteUserToEventAsync(eventId, inviterId, existingUser.Id);
        }
        if (eventEntity.AllowGuestParticipants && eventEntity.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("Reset the gift exchange before inviting additional guests.");
        }

        // Check if email invitation already exists
        var existingEmailInvite = await context.EventUsers
                .FirstOrDefaultAsync(eu => eu.EventId == eventId &&
                    eu.InviteeEmail != null && eu.InviteeEmail.ToUpper() == normalizedEmail && !eu.Deleted);

        if (existingEmailInvite != null)
        {
            throw new InvalidOperationException("This email is already invited to the event");
        }

        var eventUser = new EventUser
        {
            EventId = eventId,
            InviteeEmail = email,
            InvitationDate = DateTimeOffset.UtcNow,
            Status = "Pending",
            IsAccepted = false,
            Role = "Participant",
            CreatedOn = DateTimeOffset.UtcNow,
            UpdatedOn = DateTimeOffset.UtcNow
        };

        context.EventUsers.Add(eventUser);
        await context.SaveChangesAsync();

        // Send email invitation
        if (eventEntity.AllowGuestParticipants && eventEntity.IsGiftExchange)
        {
            await scope.ServiceProvider.GetRequiredService<GuestEventService>().SendAccessAsync(eventUser.PublicId, inviterId);
            await context.Entry(eventUser).ReloadAsync();
            return eventUser.ToModel();
        }
        var inviter = await context.Users.FindAsync(inviterId);
        var baseUri = _baseUri?.TrimEnd('/') ?? "";
        var inviteLink = $"{baseUri}/events/{eventEntity.PublicId}/accept-invite?email={Uri.EscapeDataString(email)}";
        await _emailSender.SendEventInviteEmailAsync(
            email,
            inviter?.UserName ?? inviter?.Email ?? "Someone",
            eventEntity.Name,
            inviteLink);

        return eventUser.ToModel();
    }

    public async Task<IEnumerable<EventUserModel>> GetEventInvitationsAsync(int eventId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var invitations = await context.EventUsers
            .AsNoTracking()
                    .Include(eu => eu.User)
                    .Include(eu => eu.Event)
                    .Where(eu => eu.EventId == eventId && !eu.Deleted)
                    .OrderByDescending(eu => eu.InvitationDate)
                    .ToListAsync();

        return invitations.Select(entity => entity.ToModel()).ToList();
    }

    public async Task<bool> AcceptEventInvitationAsync(int eventUserId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventUser = await context.EventUsers
                .Include(eu => eu.Event)
                    .ThenInclude(e => e.CreatedBy)
                .FirstOrDefaultAsync(eu => eu.Id == eventUserId && eu.UserId == userId && !eu.Deleted);

        if (eventUser == null)
        {
            return false;
        }

        if (IsInvitationInState(eventUser, "Accepted", isAccepted: true))
        {
            return true;
        }

        if (!string.Equals(eventUser.Status, "Pending", StringComparison.Ordinal))
        {
            return false;
        }

        eventUser.Status = "Accepted";
        eventUser.IsAccepted = true;
        eventUser.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();

        // Notify event creator (guard against missing navigation)
        var user = await context.Users.FindAsync(userId);
        var userName = user?.UserName ?? user?.Email ?? "A user";
        var creatorId = eventUser.Event.CreatedBy?.Id;

        if (!string.IsNullOrEmpty(creatorId))
        {
            await _notificationService.CreateNotificationAsync(
                userId,
                creatorId,
                "Invitation Accepted",
                $"{userName} has accepted the invitation to {eventUser.Event.Name}",
                "EventInviteAccept",
                new NotificationActionModel
                {
                    Type = "EventInvitationResponse",
                    NavigateTo = $"/events/{eventUser.Event.PublicId}"
                },
                new NotificationText("EventInvitationAccepted", userName, eventUser.Event.Name));
        }
        else
        {
            _logger.LogWarning("Event creator not loaded for EventUserId {EventUserId} (EventId {EventId})", eventUserId, eventUser.EventId);
        }

        return true;
    }

    public async Task<bool> AcceptEventInvitationByPublicIdAsync(string eventUserPublicId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventUserId = await context.EventUsers
            .Where(eventUser =>
                eventUser.PublicId == eventUserPublicId &&
                eventUser.UserId == userId &&
                !eventUser.Deleted)
            .Select(eventUser => (int?)eventUser.Id)
            .SingleOrDefaultAsync();

        return eventUserId.HasValue &&
            await AcceptEventInvitationAsync(eventUserId.Value, userId);
    }

    public async Task<bool> RejectEventInvitationAsync(int eventUserId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventUser = await context.EventUsers
                .Include(eu => eu.Event)
                .FirstOrDefaultAsync(eu => eu.Id == eventUserId && eu.UserId == userId && !eu.Deleted);

        if (eventUser == null)
        {
            return false;
        }

        if (IsInvitationInState(eventUser, "Rejected", isAccepted: false))
        {
            return true;
        }

        if (!string.Equals(eventUser.Status, "Pending", StringComparison.Ordinal))
        {
            return false;
        }

        eventUser.Status = "Rejected";
        eventUser.IsAccepted = false;
        eventUser.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();

        return true;
    }

    public async Task<bool> RejectEventInvitationByPublicIdAsync(string eventUserPublicId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventUserId = await context.EventUsers
            .Where(eventUser =>
                eventUser.PublicId == eventUserPublicId &&
                eventUser.UserId == userId &&
                !eventUser.Deleted)
            .Select(eventUser => (int?)eventUser.Id)
            .SingleOrDefaultAsync();

        return eventUserId.HasValue &&
            await RejectEventInvitationAsync(eventUserId.Value, userId);
    }

    internal static bool IsInvitationInState(EventUser eventUser, string status, bool isAccepted) =>
        string.Equals(eventUser.Status, status, StringComparison.Ordinal) &&
        eventUser.IsAccepted == isAccepted;

    public async Task<bool> CancelEventInvitationAsync(int eventUserId, string inviterId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventId = await context.EventUsers.Where(eu => eu.Id == eventUserId && !eu.Deleted)
            .Select(eu => (int?)eu.EventId).SingleOrDefaultAsync();
        if (eventId is null)
        {
            return false;
        }
        await using var transaction = await LockEventRowAsync(context, eventId.Value);
        var eventUser = await context.EventUsers
                .Include(eu => eu.Event)
                    .ThenInclude(e => e.CreatedBy)
                .FirstOrDefaultAsync(eu => eu.Id == eventUserId && !eu.Deleted);

        if (eventUser == null)
        {
            return false;
        }

        // Verify inviter is the event creator
        ValidateEventCreatorPermission(eventUser.Event, inviterId);

        if (eventUser.IsAccepted && eventUser.Event!.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("Reset the gift exchange before removing an accepted participant.");
        }
        eventUser.Deleted = true;
        eventUser.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }
        return true;
    }

    public async Task<bool> CancelEventInvitationByPublicIdAsync(string eventUserPublicId, string inviterId)
    {
        var eventUserId = await FindEventUserIdByPublicIdAsync(eventUserPublicId);
        return eventUserId.HasValue && await CancelEventInvitationAsync(eventUserId.Value, inviterId);
    }

    public async Task<bool> ResendEventInvitationByPublicIdAsync(string eventUserPublicId, string inviterId)
    {
        var eventUserId = await FindEventUserIdByPublicIdAsync(eventUserPublicId);
        return eventUserId.HasValue && await ResendEventInvitationAsync(eventUserId.Value, inviterId);
    }

    private async Task<int?> FindEventUserIdByPublicIdAsync(string eventUserPublicId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.EventUsers
            .Where(eu => eu.PublicId == eventUserPublicId && !eu.Deleted)
            .Select(eu => (int?)eu.Id)
            .SingleOrDefaultAsync();
    }

    public async Task<bool> ResendEventInvitationAsync(int eventUserId, string inviterId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventUser = await context.EventUsers
                .Include(eu => eu.Event)
                    .ThenInclude(e => e.CreatedBy)
                .Include(eu => eu.User)
                .FirstOrDefaultAsync(eu => eu.Id == eventUserId && !eu.Deleted);

        if (eventUser == null)
        {
            return false;
        }

        // Verify inviter is the event creator
        ValidateEventCreatorPermission(eventUser.Event, inviterId);

        if (eventUser.UserId is null && eventUser.Event!.AllowGuestParticipants &&
            eventUser.Status is "Pending" or "Accepted")
        {
            await scope.ServiceProvider.GetRequiredService<GuestEventService>().SendAccessAsync(eventUser.PublicId, inviterId);
            return true;
        }
        if (eventUser.Status != "Pending")
        {
            return false;
        }

        var inviter = await context.Users.FindAsync(inviterId);
        var baseUri = _baseUri?.TrimEnd('/') ?? "";

        if (eventUser.UserId != null && eventUser.User != null)
        {
            // Registered user invitation
            var inviteLink = $"{baseUri}/events/{eventUser.Event.PublicId}";
            await _emailSender.SendEventInviteEmailAsync(
                eventUser.User.Email ?? string.Empty,
                inviter?.UserName ?? inviter?.Email ?? "Someone",
                eventUser.Event.Name,
                inviteLink);

            // Send notification
            await _notificationService.CreateNotificationAsync(
                inviterId,
                eventUser.UserId,
                "Event Invitation Reminder",
                $"Reminder: You've been invited to the event: {eventUser.Event.Name}",
                "EventInvite",
                BuildEventInvitationAction(eventUser.Event.PublicId, eventUser.Id),
                new NotificationText("EventInvitationReminder", eventUser.Event.Name));
        }
        else if (eventUser.InviteeEmail != null)
        {
            // Email invitation
            var inviteLink = $"{baseUri}/events/{eventUser.Event.PublicId}/accept-invite?email={Uri.EscapeDataString(eventUser.InviteeEmail)}";
            await _emailSender.SendEventInviteEmailAsync(
                eventUser.InviteeEmail,
                inviter?.UserName ?? inviter?.Email ?? "Someone",
                eventUser.Event.Name,
                inviteLink);
        }

        eventUser.InvitationDate = DateTimeOffset.UtcNow;
        eventUser.UpdatedOn = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync();

        return true;
    }

    public async Task<IEnumerable<EventUserModel>> GetPendingInvitationsForUserAsync(string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var user = await context.Users.FindAsync(userId);
        if (user == null)
        {
            return Enumerable.Empty<EventUserModel>();
        }

        await AttachEmailInvitationsToUserAsync(context, user);

        var pendingInvitations = await context.EventUsers
            .AsNoTracking()
            .Include(eu => eu.Event)
                .ThenInclude(e => e.CreatedBy)
            .Include(eu => eu.User)
            .Where(eu =>
                !eu.Deleted &&
                eu.UserId == userId &&
                eu.Status == "Pending" &&
                eu.Event != null &&
                !eu.Event.Deleted)
            .OrderByDescending(eu => eu.InvitationDate)
            .ToListAsync();

        return pendingInvitations.Select(invitation =>
        {
            var model = invitation.ToModel();
            model.Event = new EventModel
            {
                Name = invitation.Event.Name,
                Date = invitation.Event.Date,
                PublicId = invitation.Event.PublicId,
                CreatedBy = invitation.Event.CreatedBy is null
                    ? null
                    : new ApplicationUserModel
                    {
                        Id = invitation.Event.CreatedBy.Id,
                        UserName = invitation.Event.CreatedBy.UserName ?? string.Empty,
                        Email = string.Empty
                    },
                EventUsers = []
            };
            return model;
        }).ToList();
    }

    // PublicId-based methods for public routes
    public async Task<EventModel> GetEventByPublicIdAsync(string publicId, string requestingUserId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .AsNoTracking()
            .Include(e => e.CreatedBy)
            .Include(e => e.CopiedFromEvent)
            .Include(e => e.AvoidPairingsFromEvent)
            .Include(e => e.EventUsers)
                .ThenInclude(eu => eu.User)
            .Include(e => e.EventWishlists
                .Where(w => !w.Deleted && !w.IsArchived && !w.IsPrivate))
                .ThenInclude(ew => ew.Owner)
            .Include(e => e.GiftExchanges)
                .ThenInclude(ge => ge.Receiver)
            .FirstOrDefaultAsync(e => e.PublicId == publicId && !e.Deleted);

        if (eventEntity == null)
        {
            throw new KeyNotFoundException($"Event with publicId {publicId} not found");
        }

        var isMember = IsEventMember(eventEntity, requestingUserId);
        var isPendingInvitee = IsPendingInvitee(eventEntity, requestingUserId);
        if (!isMember && !isPendingInvitee)
        {
            throw new UnauthorizedAccessException("You must be a member of this event.");
        }

        var eventModel = eventEntity.ToModel();
        var isOwner = IsEventOwner(eventEntity, requestingUserId);
        if (!isOwner || eventEntity.CopiedFromEvent?.Deleted == true)
        {
            eventModel.CopiedFromEventPublicId = null;
            eventModel.CopiedFromEventName = null;
        }
        if (isOwner && eventEntity.IsGiftExchange && eventEntity.AvoidPairingsFromEvent is { Deleted: false } avoided)
        {
            eventModel.AvoidsPreviousPairings = true;
            eventModel.AvoidPairingsFromEventPublicId = avoided.PublicId;
            eventModel.AvoidPairingsFromEventName = avoided.Name;
        }
        if (isPendingInvitee)
        {
            eventModel.EventUsers = [];
            eventModel.EventWishlists = [];
            eventModel.GiftExchanges = [];
            eventModel.PairingRules = [];
        }
        FilterGiftExchangeVisibility(eventModel, requestingUserId);
        FilterWishlistVisibility(eventModel.EventWishlists, requestingUserId);
        RemoveParticipantEmails(eventModel, IsEventOwner(eventEntity, requestingUserId));
        return eventModel;
    }

    public async Task<EventModel> RunEventAgainByPublicIdAsync(string eventPublicId, RunEventAgainRequest request, string ownerId)
    {
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw new InvalidOperationException("Give the new event a name.");
        }

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var source = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
                .ThenInclude(eu => eu.User)
            .Include(e => e.PairingRules)
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        if (!IsEventOwner(source, ownerId))
        {
            if (!IsEventMember(source, ownerId) && !IsPendingInvitee(source, ownerId))
            {
                throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");
            }

            throw new UnauthorizedAccessException("Only the event creator can perform this action");
        }

        var now = DateTimeOffset.UtcNow;
        var copy = new Event
        {
            Name = name,
            Description = source.Description,
            Date = request.Date.ToUniversalTime(),
            CreatedBy = source.CreatedBy,
            CopiedFromEvent = source,
            AvoidPairingsFromEvent = request.AvoidPreviousPairings && source.IsGiftExchange && source.NamesDrawnOn.HasValue ? source : null,
            IsRecurring = true,
            Budget = source.Budget,
            BudgetCurrency = source.BudgetCurrency,
            IsGiftExchange = source.IsGiftExchange,
            GiftExchangeStyle = NormalizeGiftExchangeStyle(source.GiftExchangeStyle),
            UseGiftBoxReveal = source.UseGiftBoxReveal,
            AllowGuestParticipants = source.AllowGuestParticipants,
            Tags = source.Tags,
            CreatedOn = now,
            UpdatedOn = now
        };

        var copiedUserIds = new HashSet<string>(StringComparer.Ordinal);
        var copiedEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invitedUsers = new List<ApplicationUser>();
        var invitedEmails = new List<string>();
        foreach (var member in source.EventUsers.Where(eu => !eu.Deleted && eu.Status != "Rejected").OrderBy(eu => eu.Id))
        {
            var email = NormalizeEmail(member.InviteeEmail);
            if (member.UserId is not null)
            {
                if (member.UserId == ownerId || member.User is null || !copiedUserIds.Add(member.UserId))
                {
                    continue;
                }

                invitedUsers.Add(member.User);
            }
            else if (email is null || !copiedEmails.Add(email))
            {
                continue;
            }
            else
            {
                invitedEmails.Add(email);
            }

            copy.EventUsers.Add(new EventUser
            {
                UserId = member.UserId,
                InviteeEmail = member.UserId is null ? email : null,
                InvitationDate = now,
                Status = "Pending",
                IsAccepted = false,
                Role = "Participant",
                CreatedOn = now,
                UpdatedOn = now
            });
        }

        bool isKept(string? userId, string? inviteeEmail)
        {
            var normalized = NormalizeEmail(inviteeEmail);
            return (userId is not null && (userId == ownerId || copiedUserIds.Contains(userId))) ||
                (normalized is not null && copiedEmails.Contains(normalized));
        }

        foreach (var rule in source.PairingRules.Where(r => !r.Deleted &&
            isKept(r.SourceUserId, r.SourceInviteeEmail) && isKept(r.TargetUserId, r.TargetInviteeEmail)))
        {
            copy.PairingRules.Add(new CustomPairingRule
            {
                SourceUserId = rule.SourceUserId,
                SourceInviteeEmail = rule.SourceInviteeEmail,
                TargetUserId = rule.TargetUserId,
                TargetInviteeEmail = rule.TargetInviteeEmail,
                RuleType = rule.RuleType,
                RuleDescription = rule.RuleDescription,
                CreatedOn = now,
                UpdatedOn = now
            });
        }

        context.Events.Add(copy);
        await context.SaveChangesAsync();

        var inviterName = source.CreatedBy.UserName ?? source.CreatedBy.Email ?? "Someone";
        var baseUri = _baseUri?.TrimEnd('/') ?? "";
        try
        {
            foreach (var eventUser in copy.EventUsers.Where(eu => eu.UserId is not null))
            {
                var invitee = invitedUsers.First(u => u.Id == eventUser.UserId);
                await _notificationService.CreateNotificationAsync(
                    ownerId,
                    invitee.Id,
                    "Event Invitation",
                    $"You've been invited to the event: {copy.Name}",
                    "EventInvite",
                    BuildEventInvitationAction(copy.PublicId, eventUser.Id),
                    new NotificationText("EventInvitation", copy.Name));
                await _emailSender.SendEventInviteEmailAsync(
                    invitee.Email ?? string.Empty, inviterName, copy.Name, $"{baseUri}/events/{copy.PublicId}");
            }

            foreach (var email in invitedEmails)
            {
                if (copy.AllowGuestParticipants && copy.IsGiftExchange)
                {
                    var guest = copy.EventUsers.Single(p => p.InviteeEmail == email);
                    await scope.ServiceProvider.GetRequiredService<GuestEventService>().SendAccessAsync(guest.PublicId, ownerId);
                    continue;
                }
                await _emailSender.SendEventInviteEmailAsync(
                    email, inviterName, copy.Name,
                    $"{baseUri}/events/{copy.PublicId}/accept-invite?email={Uri.EscapeDataString(email)}");
            }
        }
        catch (Exception ex)
        {
            // The event and invitations exist; the organizer can resend from the event page.
            _logger.LogWarning(ex, "Failed to send some invitations for rerun event {EventPublicId}", copy.PublicId);
        }

        return await GetEventByPublicIdAsync(copy.PublicId, ownerId);
    }

    public async Task<EventModel> UpdateEventByPublicIdAsync(string publicId, EventModel evt, string requestorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existingEvent = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == publicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {publicId} not found");

        return await UpdateEventAsync(existingEvent.Id, evt, requestorId);
    }

    public async Task DeleteEventByPublicIdAsync(string publicId, string requestorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existingEvent = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == publicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {publicId} not found");

        await DeleteEventAsync(existingEvent.Id, requestorId);
    }

    public async Task<bool> AddUserToEventByPublicIdAsync(
        string eventPublicId,
        string userId,
        string requestorId,
        string role = "Participant")
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await AddUserToEventAsync(eventEntity.Id, userId, requestorId, role);
    }

    public async Task<bool> RemoveUserFromEventByPublicIdAsync(string eventPublicId, string userId, string requestorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestorId);

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await RemoveUserFromEventAsync(eventEntity.Id, userId, requestorId);
    }

    public async Task<IEnumerable<WishlistModel>> GetEventWishlistsByPublicIdAsync(string eventPublicId, string? requestingUserId = null)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await GetEventWishlistsAsync(eventEntity.Id, requestingUserId);
    }

    public async Task<WishlistModel> CreateEventWishlistByPublicIdAsync(string eventPublicId, WishlistModel wishlistModel, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await CreateEventWishlistAsync(eventEntity.Id, wishlistModel, ownerId);
    }

    public async Task<WishlistModel> AttachWishlistByPublicIdAsync(string eventPublicId, string wishlistPublicId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist with publicId {wishlistPublicId} not found");

        return await AttachWishlistAsync(eventEntity.Id, wishlist.Id, userId);
    }

    public async Task<bool> DetachWishlistByPublicIdAsync(string eventPublicId, string wishlistPublicId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        var wishlist = await context.Wishlists
            .FirstOrDefaultAsync(w => w.PublicId == wishlistPublicId && !w.Deleted)
            ?? throw new KeyNotFoundException($"Wishlist with publicId {wishlistPublicId} not found");

        return await DetachWishlistAsync(eventEntity.Id, wishlist.Id, userId);
    }

    public async Task<IEnumerable<EventReservedItemModel>> GetReservedItemsForUserByPublicIdAsync(string eventPublicId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        if (!IsEventMember(eventEntity, userId))
        {
            throw new UnauthorizedAccessException("You must be part of this event to view reserved items.");
        }

        var reservations = await context.ItemReservations
            .AsNoTracking()
            .Include(r => r.WishlistItem)
                .ThenInclude(i => i.Wishlist!)
                    .ThenInclude(w => w.Owner)
            .Where(r => !r.Deleted &&
                        r.UserId == userId &&
                        r.WishlistItem != null &&
                        !r.WishlistItem.Deleted &&
                        r.WishlistItem.Wishlist != null &&
                        !r.WishlistItem.Wishlist.Deleted &&
                        !r.WishlistItem.Wishlist.IsArchived &&
                        r.WishlistItem.Wishlist.EventId == eventEntity.Id)
            .OrderBy(r => r.ReservationDate)
            .ThenBy(r => r.WishlistItem!.Wishlist!.Name)
            .ThenBy(r => r.WishlistItem!.Name)
            .ToListAsync();

        return reservations.Select(reservation =>
        {
            var wishlist = reservation.WishlistItem!.Wishlist!;
            var ownerName = wishlist.Owner?.UserName ?? wishlist.Owner?.Email;
            if (string.IsNullOrWhiteSpace(ownerName) && string.IsNullOrWhiteSpace(wishlist.OwnerId))
            {
                ownerName = "Shared Event List";
            }

            return new EventReservedItemModel
            {
                ItemId = reservation.WishlistItemId,
                ItemPublicId = reservation.WishlistItem.PublicId,
                ItemName = reservation.WishlistItem.Name,
                Description = reservation.WishlistItem.Description,
                Url = reservation.WishlistItem.Url,
                Image = reservation.WishlistItem.Image,
                WhereToBuy = reservation.WishlistItem.WhereToBuy,
                Price = reservation.WishlistItem.Price,
                PriceCurrency = reservation.WishlistItem.PriceCurrency,
                WishlistName = wishlist.Name,
                WishlistPublicId = wishlist.PublicId,
                WishlistOwnerId = wishlist.OwnerId,
                WishlistOwnerName = ownerName,
                WishlistOwnerEmail = wishlist.Owner?.Email,
                ReservedOn = reservation.ReservationDate,
                IsAnonymous = reservation.IsAnonymous
            };
        }).ToList();
    }

    public async Task<EventUserModel> InviteUserToEventByPublicIdAsync(string eventPublicId, string inviterId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await InviteUserToEventAsync(eventEntity.Id, inviterId, userId);
    }

    public async Task<EventUserModel> InviteByEmailToEventByPublicIdAsync(string eventPublicId, string inviterId, string email)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await InviteByEmailToEventAsync(eventEntity.Id, inviterId, email);
    }

    public async Task<IEnumerable<EventUserModel>> GetEventInvitationsByPublicIdAsync(string eventPublicId, string requestorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        ValidateEventCreatorPermission(eventEntity, requestorId);
        return await GetEventInvitationsAsync(eventEntity.Id);
    }

    public async Task<EventUserModel?> ClaimEventInvitationByEmailAsync(string eventPublicId, string userId, string? email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventPublicId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ArgumentException("Invitation email is required to claim an event invite.", nameof(email));
        }

        var normalizedEmail = NormalizeEmail(email)
            ?? throw new ArgumentException("Invitation email is required to claim an event invite.", nameof(email));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var user = await context.Users.FindAsync(userId)
            ?? throw new KeyNotFoundException($"User with id {userId} not found");

        if (string.IsNullOrWhiteSpace(user.Email) ||
            !string.Equals(NormalizeEmail(user.Email), normalizedEmail, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Sign in with the email address that received this invitation.");
        }

        var eventId = await context.Events.Where(e => e.PublicId == eventPublicId && !e.Deleted)
            .Select(e => (int?)e.Id).SingleOrDefaultAsync()
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");
        await using var transaction = await LockEventRowAsync(context, eventId);
        var eventEntity = await context.Events.SingleAsync(e => e.Id == eventId && !e.Deleted);
        var eventUser = await context.EventUsers
            .Include(eu => eu.Event)
            .Include(eu => eu.User)
            .FirstOrDefaultAsync(eu =>
                eu.EventId == eventEntity.Id &&
                !eu.Deleted &&
                (eu.UserId == userId ||
                 (eu.InviteeEmail != null && eu.InviteeEmail.ToLower() == normalizedEmail)));

        if (eventUser == null)
        {
            return null;
        }

        var updatedParticipantLink = false;

        if (string.IsNullOrEmpty(eventUser.UserId))
        {
            if ((eventEntity.AllowGuestParticipants || eventUser.GuestDisplayName is not null) && !user.EmailConfirmed)
            {
                throw new UnauthorizedAccessException("Confirm your invited email before claiming guest participation.");
            }
            eventUser.UserId = userId;
            eventUser.GuestTokenHash = null;
            eventUser.GuestAccessExpiresOn = null;
            eventUser.UpdatedOn = DateTimeOffset.UtcNow;
            eventUser.User = user;
            updatedParticipantLink = true;
        }
        else if (eventUser.User == null)
        {
            eventUser.User = user;
        }

        if (eventUser.Event == null)
        {
            eventUser.Event = eventEntity;
        }

        if (updatedParticipantLink)
        {
            await UpdateEventParticipantReferencesAsync(context, eventEntity.Id, userId, normalizedEmail);
            await context.SaveChangesAsync();
        }
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        return eventUser.ToModel();
    }

    private static async Task<bool> AttachEmailInvitationsToUserAsync(ApplicationDbContext context, ApplicationUser user)
    {
        if (string.IsNullOrWhiteSpace(user.Email))
        {
            return false;
        }

        var normalizedEmail = NormalizeEmail(user.Email);

        if (string.IsNullOrEmpty(normalizedEmail))
        {
            return false;
        }

        var eligibleInvitations = context.EventUsers
            .Where(eu =>
                eu.UserId == null &&
                !eu.Deleted &&
                !eu.Event!.Deleted &&
                (eu.Status == "Pending" || (eu.Status == "Accepted" &&
                    (eu.Event!.AllowGuestParticipants || eu.GuestDisplayName != null))) &&
                ((!eu.Event!.AllowGuestParticipants && eu.GuestDisplayName == null) || user.EmailConfirmed) &&
                eu.InviteeEmail != null &&
                eu.InviteeEmail.ToLower() == normalizedEmail);
        var affectedEventIds = await eligibleInvitations.Select(eu => eu.EventId).Distinct().Order().ToListAsync();
        var attached = false;

        foreach (var eventId in affectedEventIds)
        {
            await using var transaction = await LockEventRowAsync(context, eventId);
            var invitations = await eligibleInvitations.Where(eu => eu.EventId == eventId).ToListAsync();
            foreach (var eventUser in invitations)
            {
                eventUser.UserId = user.Id;
                eventUser.GuestTokenHash = null;
                eventUser.GuestAccessExpiresOn = null;
                eventUser.UpdatedOn = DateTimeOffset.UtcNow;
                attached = true;
            }
            await UpdateEventParticipantReferencesAsync(context, eventId, user.Id, normalizedEmail);
            await context.SaveChangesAsync();
            if (transaction is not null)
            {
                await transaction.CommitAsync();
            }
        }

        return attached;
    }

    private static void ValidateEventCreatorPermission(Event eventEntity, string userId)
    {
        if (eventEntity.CreatedBy.Id != userId)
        {
            throw new UnauthorizedAccessException("Only the event creator can perform this action");
        }
    }

    private static NotificationActionModel BuildEventInvitationAction(string eventPublicId, int eventUserId)
    {
        var action = new NotificationActionModel
        {
            Type = "EventInvitation",
            NavigateTo = $"/events/{eventPublicId}",
            Options = new List<NotificationActionOptionModel>
            {
                new() { Key = "accept", Label = "Accept", IsPrimary = true },
                new() { Key = "decline", Label = "Decline" }
            }
        };

        action.Parameters["eventPublicId"] = eventPublicId;
        action.Parameters["eventUserId"] = eventUserId.ToString(CultureInfo.InvariantCulture);
        return action;
    }

    // Gift Exchange methods
    public async Task<EventModel> DrawNamesAsync(int eventId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await LockEventRowAsync(context, eventId);

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
                .ThenInclude(eu => eu.User)
            .Include(e => e.GiftExchanges)
            .Include(e => e.PairingRules)
                .ThenInclude(pr => pr.SourceUser)
            .Include(e => e.PairingRules)
                .ThenInclude(pr => pr.TargetUser)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with id {eventId} not found");

        ValidateEventCreatorPermission(eventEntity, ownerId);

        if (!eventEntity.IsGiftExchange)
        {
            throw new InvalidOperationException(UiText.Get("PastMatches.NotGiftExchange"));
        }

        if (eventEntity.AssignmentsRevealedOn.HasValue)
        {
            throw new InvalidOperationException("The assignments were already revealed, so the names can no longer be drawn again.");
        }

        if (eventEntity.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("Names have already been drawn for this event.");
        }

        var participants = BuildGiftExchangeParticipants(eventEntity);

        if (participants.Count < 2)
        {
            throw new InvalidOperationException("Need at least 2 participants to draw names.");
        }

        // Get exclusion rules
        var exclusions = eventEntity.PairingRules
            .Where(pr => pr.RuleType == "Exclusion" && !pr.Deleted)
            .Select(pr => new PairingExclusion(
                pr.SourceUserId,
                NormalizeEmail(pr.SourceInviteeEmail),
                pr.TargetUserId,
                NormalizeEmail(pr.TargetInviteeEmail)))
            .ToList();

        // When the organizer chose a past exchange, none of its matches may repeat.
        var previousPairings = await LoadPreviousPairingsAsync(context, eventId);
        var assignments = previousPairings.Count > 0
            ? FindCompleteMatching(participants, [.. exclusions, .. previousPairings])
            : DrawNamesWithExclusions(participants, exclusions);

        if (assignments == null && previousPairings.Count > 0 && FindCompleteMatching(participants, exclusions) is not null)
        {
            throw new InvalidOperationException(UiText.Get("PastMatches.NoValidDraw"));
        }

        if (assignments == null)
        {
            throw new InvalidOperationException("Unable to create valid gift exchange assignments with the current pairing rules. Please review the exclusion rules.");
        }

        // Clear existing gift exchanges (shouldn't happen, but just in case)
        var existingExchanges = await context.GiftExchanges
            .Where(ge => ge.EventId == eventId)
            .ToListAsync();
        context.GiftExchanges.RemoveRange(existingExchanges);

        // Create gift exchange records
        foreach (var (giver, receiver) in assignments)
        {
            var giftExchange = new GiftExchange
            {
                EventId = eventId,
                GiverId = giver.UserId,
                GiverEmail = giver.Email,
                GiverParticipantId = giver.ParticipantId,
                ReceiverId = receiver.UserId,
                ReceiverEmail = receiver.Email,
                ReceiverParticipantId = receiver.ParticipantId,
                IsAnonymous = false,
                ReceiverPreferences = string.Empty,
                Budget = eventEntity.Budget,
                BudgetCurrency = eventEntity.BudgetCurrency,
                CreatedOn = DateTimeOffset.UtcNow,
                UpdatedOn = DateTimeOffset.UtcNow
            };
            context.GiftExchanges.Add(giftExchange);
        }

        eventEntity.NamesDrawnOn = DateTimeOffset.UtcNow;
        eventEntity.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        // Send notifications to all participants
        var baseUri = _baseUri?.TrimEnd('/') ?? "";
        var eventLink = $"{baseUri}/events/{eventEntity.PublicId}";
        var deliveryFailures = 0;
        foreach (var (giver, receiver) in assignments)
        {
            try
            {
                var receiverName = receiver.DisplayName;
                var userId = giver.UserId;
                var email = giver.Email;
                if (userId is null && eventEntity.AllowGuestParticipants && giver.ParticipantId.HasValue)
                {
                    var guest = eventEntity.EventUsers.Single(p => p.Id == giver.ParticipantId);
                    try
                    {
                        await scope.ServiceProvider.GetRequiredService<GuestEventService>().SendAccessAsync(guest.PublicId, ownerId);
                        continue;
                    }
                    catch (InvalidOperationException)
                    {
                        var attached = await context.EventUsers.AsNoTracking().Include(p => p.User)
                            .SingleAsync(p => p.Id == guest.Id && !p.Deleted);
                        if (attached.UserId is null)
                        {
                            throw;
                        }
                        userId = attached.UserId;
                        email = attached.User!.Email!;
                    }
                }
                if (!string.IsNullOrWhiteSpace(userId))
                {
                    await _notificationService.CreateNotificationAsync(
                        ownerId, userId,
                        eventEntity.UseGiftBoxReveal ? "Your gift exchange match is ready" : "Gift Exchange Names Drawn!",
                        eventEntity.UseGiftBoxReveal
                            ? $"Your match for {eventEntity.Name} is ready. Open your gift to see who you're shopping for."
                            : $"Your gift exchange recipient for {eventEntity.Name} is {receiverName}!",
                        "GiftExchangeDrawn",
                        text: eventEntity.UseGiftBoxReveal
                            ? new NotificationText("DrawPrivate", eventEntity.Name)
                            : new NotificationText("DrawOpen", eventEntity.Name, receiverName));
                }
                if (!string.IsNullOrWhiteSpace(email))
                {
                    await _emailSender.SendGiftExchangeDrawnEmailAsync(
                        email, eventEntity.Name, eventEntity.UseGiftBoxReveal ? null : receiverName, eventLink);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or SmtpException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "Draw notification delivery failed for event {EventPublicId}, participant {ParticipantKey}",
                    eventEntity.PublicId, giver.Key);
                deliveryFailures++;
            }
        }
        if (deliveryFailures > 0)
        {
            throw new HttpRequestException($"Names were drawn, but {deliveryFailures} participant notification(s) could not be delivered. Check the event and resend private access for affected guests.");
        }

        return await GetEventAsync(eventId);
    }

    private static async Task<List<PairingExclusion>> LoadPreviousPairingsAsync(ApplicationDbContext context, int eventId)
    {
        var previousEventId = await context.Events
            .Where(e => e.Id == eventId)
            .Select(e => EF.Property<int?>(e, "AvoidPairingsFromEventId"))
            .FirstOrDefaultAsync();
        if (previousEventId is null)
        {
            return [];
        }

        var previous = await context.GiftExchanges
            .AsNoTracking()
            .Where(ge => ge.EventId == previousEventId && !ge.Deleted && !ge.Event!.Deleted && ge.Event.NamesDrawnOn != null)
            .ToListAsync();
        if (previous.Count == 0)
        {
            // Never silently allow repeats when the chosen history disappeared.
            throw new InvalidOperationException(UiText.Get("PastMatches.ResetOrDeleted"));
        }

        return previous
            .Select(ge => new PairingExclusion(ge.GiverId, NormalizeEmail(ge.GiverEmail), ge.ReceiverId, NormalizeEmail(ge.ReceiverEmail)))
            .ToList();
    }

    public async Task<IReadOnlyList<PastExchangeOptionModel>> GetPastExchangeOptionsByPublicIdAsync(string eventPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await LoadOwnedEventForPastPairingsAsync(context, eventPublicId, ownerId);
        return await PastExchangeCandidates(context, eventEntity)
            .OrderByDescending(e => e.Date)
            .Select(e => new PastExchangeOptionModel { PublicId = e.PublicId, Name = e.Name, Date = e.Date })
            .ToListAsync();
    }

    public async Task<PastExchangeOptionModel?> SetAvoidedPastExchangeByPublicIdAsync(string eventPublicId, string? previousEventPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await LockEventRowAsync(context, await context.Events
            .Where(e => e.PublicId == eventPublicId && !e.Deleted)
            .Select(e => e.Id)
            .FirstOrDefaultAsync());
        var eventEntity = await LoadOwnedEventForPastPairingsAsync(context, eventPublicId, ownerId);
        if (!eventEntity.IsGiftExchange)
        {
            throw new InvalidOperationException(UiText.Get("PastMatches.NotGiftExchange"));
        }

        if (eventEntity.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException(UiText.Get("PastMatches.DrawAlreadyHappened"));
        }

        Event? previous = null;
        if (!string.IsNullOrWhiteSpace(previousEventPublicId))
        {
            previous = await PastExchangeCandidates(context, eventEntity)
                .FirstOrDefaultAsync(e => e.PublicId == previousEventPublicId)
                ?? throw new InvalidOperationException(UiText.Get("PastMatches.ChooseDrawnExchange"));
        }

        eventEntity.AvoidPairingsFromEvent = previous;
        eventEntity.UpdatedOn = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        return previous is null
            ? null
            : new PastExchangeOptionModel { PublicId = previous.PublicId, Name = previous.Name, Date = previous.Date };
    }

    private async Task<Event> LoadOwnedEventForPastPairingsAsync(ApplicationDbContext context, string eventPublicId, string ownerId)
    {
        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .Include(e => e.AvoidPairingsFromEvent)
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        if (!IsEventOwner(eventEntity, ownerId))
        {
            if (!IsEventMember(eventEntity, ownerId) && !IsPendingInvitee(eventEntity, ownerId))
            {
                throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");
            }

            throw new UnauthorizedAccessException("Only the event creator can perform this action");
        }

        return eventEntity;
    }

    private static IQueryable<Event> PastExchangeCandidates(ApplicationDbContext context, Event eventEntity)
    {
        var eventId = eventEntity.Id;
        var organizerId = eventEntity.CreatedBy.Id;
        return context.Events.Where(e =>
            e.Id != eventId &&
            !e.Deleted &&
            e.IsGiftExchange &&
            e.NamesDrawnOn != null &&
            e.CreatedBy.Id == organizerId);
    }

    public async Task<EventModel> DrawNamesByPublicIdAsync(string eventPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await DrawNamesAsync(eventEntity.Id, ownerId);
    }

    // Serializes reveal and reset on the event row so neither can act on a stale check.
    internal static async Task<IDbContextTransaction?> LockEventRowAsync(ApplicationDbContext context, int eventId)
    {
        if (!context.Database.IsRelational())
        {
            return null;
        }

        var transaction = await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"Events\" WHERE \"Id\" = {eventId} FOR UPDATE");
        return transaction;
    }

    public async Task<EventModel> ResetGiftExchangeAsync(int eventId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var lockTransaction = await LockEventRowAsync(context, eventId);

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
                .ThenInclude(eu => eu.User)
            .Include(e => e.GiftExchanges)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with id {eventId} not found");

        ValidateEventCreatorPermission(eventEntity, ownerId);

        if (!eventEntity.IsGiftExchange)
        {
            throw new InvalidOperationException(UiText.Get("PastMatches.NotGiftExchange"));
        }

        if (!eventEntity.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("No gift exchange to reset - names have not been drawn yet.");
        }

        if (eventEntity.AssignmentsRevealedOn.HasValue)
        {
            throw new InvalidOperationException("The assignments were already revealed, so the gift exchange can no longer be reset.");
        }

        // Delete all gift exchange records
        var giftExchanges = await context.GiftExchanges
            .Where(ge => ge.EventId == eventId)
            .ToListAsync();
        context.GiftExchanges.RemoveRange(giftExchanges);
        foreach (var guest in eventEntity.EventUsers.Where(p => p.UserId is null))
        {
            guest.GuestTokenHash = null;
            guest.GuestAccessExpiresOn = null;
            guest.GuestEmailSentOn = null;
        }

        // Reset the NamesDrawnOn timestamp
        eventEntity.NamesDrawnOn = null;
        eventEntity.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        if (lockTransaction is not null)
        {
            await lockTransaction.CommitAsync();
        }

        // Send notifications to participants whose assignments were reset.
        var baseUri = _baseUri?.TrimEnd('/') ?? "";
        var eventLink = $"{baseUri}/events/{eventEntity.PublicId}";

        var participants = new List<(string userId, string? email)> { (eventEntity.CreatedBy.Id, eventEntity.CreatedBy.Email) };

        foreach (var eu in eventEntity.EventUsers.Where(IsEligibleGiftExchangeParticipant))
        {
            if (!string.IsNullOrEmpty(eu.UserId) && eu.User?.Email != null)
            {
                participants.Add((eu.UserId, eu.User.Email));
            }
            else if (!string.IsNullOrEmpty(eu.InviteeEmail))
            {
                // Email-only invites (not yet registered)
                participants.Add((string.Empty, eu.InviteeEmail));
            }
        }

        foreach (var (userId, email) in participants)
        {
            if (!string.IsNullOrEmpty(email))
            {
                await _emailSender.SendGiftExchangeResetEmailAsync(
                    email,
                    eventEntity.Name,
                    eventLink);

                if (!string.IsNullOrEmpty(userId))
                {
                    await _notificationService.CreateNotificationAsync(
                        ownerId,
                        userId,
                        "Gift Exchange Reset",
                        $"The gift exchange for {eventEntity.Name} has been reset.",
                        "GiftExchangeReset",
                        text: new NotificationText("DrawReset", eventEntity.Name));
                }
            }
        }

        return await GetEventAsync(eventId);
    }

    public async Task<EventModel> ResetGiftExchangeByPublicIdAsync(string eventPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await ResetGiftExchangeAsync(eventEntity.Id, ownerId);
    }

    private sealed record GiftExchangeParticipant(string Key, string? UserId, string Email, string NormalizedEmail, string DisplayName, int? ParticipantId);
    private sealed record PairingExclusion(string? SourceUserId, string? SourceEmail, string? TargetUserId, string? TargetEmail);

    private static List<GiftExchangeParticipant> BuildGiftExchangeParticipants(Event eventEntity)
    {
        ArgumentNullException.ThrowIfNull(eventEntity);

        if (eventEntity.CreatedBy == null)
        {
            throw new InvalidOperationException("Event is missing the organizer details needed for drawing names.");
        }

        var participants = new List<GiftExchangeParticipant>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void addParticipant(string key, string? userId, string? email, string? displayName, int? participantId = null)
        {
            if (string.IsNullOrWhiteSpace(email))
            {
                var name = displayName ?? userId ?? "Participant";
                throw new InvalidOperationException($"Cannot include {name} in the gift exchange because no email address is on file.");
            }

            if (seenKeys.Add(key))
            {
                var trimmedEmail = email.Trim();
                var normalizedEmail = NormalizeEmail(trimmedEmail)!;
                var resolvedName = string.IsNullOrWhiteSpace(displayName) ? trimmedEmail : displayName;
                participants.Add(new GiftExchangeParticipant(key, userId, trimmedEmail, normalizedEmail, resolvedName, participantId));
            }
        }

        addParticipant($"user:{eventEntity.CreatedBy.Id}",
            eventEntity.CreatedBy.Id,
            eventEntity.CreatedBy.Email,
            PublicDisplayName.ForGiftRecipient(eventEntity.CreatedBy.UserName, null));

        foreach (var eventUser in eventEntity.EventUsers.Where(IsEligibleGiftExchangeParticipant).OrderBy(eu => eu.Id))
        {
            if (!string.IsNullOrWhiteSpace(eventUser.UserId) && eventUser.User != null)
            {
                addParticipant($"user:{eventUser.UserId}",
                    eventUser.UserId,
                    eventUser.User.Email,
                    PublicDisplayName.ForGiftRecipient(eventUser.User.UserName, eventUser.GuestDisplayName),
                    eventUser.Id);
            }
            else if (!string.IsNullOrWhiteSpace(eventUser.InviteeEmail))
            {
                var normalizedEmail = eventUser.InviteeEmail.Trim();
                addParticipant($"invite:{eventUser.Id}",
                    null,
                    normalizedEmail,
                    eventUser.GuestDisplayName ?? normalizedEmail,
                    eventUser.Id);
            }
        }

        return participants;
    }

    internal static bool IsEligibleGiftExchangeParticipant(EventUser participant) =>
        !participant.Deleted &&
        participant.IsAccepted &&
        string.Equals(participant.Status, "Accepted", StringComparison.OrdinalIgnoreCase);

    private static List<(GiftExchangeParticipant giver, GiftExchangeParticipant receiver)>? DrawNamesWithExclusions(
        IReadOnlyList<GiftExchangeParticipant> participants,
        List<PairingExclusion> exclusions)
    {
        const int maxAttempts = 1000;
        var random = new Random();

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            var receivers = participants.ToList();
            var assignments = new List<(GiftExchangeParticipant giver, GiftExchangeParticipant receiver)>();
            var isValid = true;

            // Shuffle receivers
            for (int i = receivers.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (receivers[j], receivers[i]) = (receivers[i], receivers[j]);
            }

            // Try to assign each giver to a receiver
            for (int i = 0; i < participants.Count; i++)
            {
                var giver = participants[i];
                var receiver = receivers[i];

                // Check if giver is assigned to themselves
                if (ReferenceEquals(giver, receiver) || string.Equals(giver.Key, receiver.Key, StringComparison.Ordinal))
                {
                    isValid = false;
                    break;
                }

                // Check if assignment violates exclusion rules (only meaningful for registered users)
                if (exclusions.Any(e =>
                        MatchesParticipant(e.SourceUserId, e.SourceEmail, giver) &&
                        MatchesParticipant(e.TargetUserId, e.TargetEmail, receiver)))
                {
                    isValid = false;
                    break;
                }

                assignments.Add((giver, receiver));
            }

            if (isValid)
            {
                return assignments;
            }
        }

        return null; // Failed to find valid assignment
    }

    // Randomized backtracking, so a null result means no assignment satisfies every exclusion
    // (unless the step budget was exhausted on a very large group).
    private static List<(GiftExchangeParticipant giver, GiftExchangeParticipant receiver)>? FindCompleteMatching(
        IReadOnlyList<GiftExchangeParticipant> participants,
        List<PairingExclusion> exclusions)
    {
        const int stepBudget = 200_000;
        var random = new Random();
        var count = participants.Count;
        var allowed = new List<int>[count];
        for (var g = 0; g < count; g++)
        {
            allowed[g] = Enumerable.Range(0, count)
                .Where(r => r != g &&
                    !exclusions.Any(e =>
                        MatchesParticipant(e.SourceUserId, e.SourceEmail, participants[g]) &&
                        MatchesParticipant(e.TargetUserId, e.TargetEmail, participants[r])))
                .OrderBy(_ => random.Next())
                .ToList();
        }

        var order = Enumerable.Range(0, count).OrderBy(g => allowed[g].Count).ToArray();
        var chosen = new int[count];
        var taken = new bool[count];
        var steps = 0;

        bool place(int position)
        {
            if (position == count)
            {
                return true;
            }

            var giver = order[position];
            foreach (var receiver in allowed[giver])
            {
                if (taken[receiver])
                {
                    continue;
                }

                if (++steps > stepBudget)
                {
                    return false;
                }

                taken[receiver] = true;
                chosen[giver] = receiver;
                if (place(position + 1))
                {
                    return true;
                }

                taken[receiver] = false;
            }

            return false;
        }

        if (!place(0))
        {
            return null;
        }

        return Enumerable.Range(0, count).Select(g => (participants[g], participants[chosen[g]])).ToList();
    }

    private static bool MatchesParticipant(string? userId, string? email, GiftExchangeParticipant participant)
    {
        if (!string.IsNullOrEmpty(userId) && string.Equals(participant.UserId, userId, StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(email))
        {
            return string.Equals(participant.NormalizedEmail, NormalizeEmail(email), StringComparison.Ordinal);
        }

        return false;
    }

    private static bool ParticipantExists(IEnumerable<GiftExchangeParticipant> participants, string? userId, string? normalizedEmail) =>
        participants.Any(p =>
            (!string.IsNullOrEmpty(userId) && string.Equals(p.UserId, userId, StringComparison.Ordinal)) ||
            (!string.IsNullOrEmpty(normalizedEmail) && string.Equals(p.NormalizedEmail, normalizedEmail, StringComparison.Ordinal)));

    private static bool HasParticipantIdentifier(string? userId, string? normalizedEmail) =>
        !string.IsNullOrEmpty(userId) || !string.IsNullOrEmpty(normalizedEmail);

    private static bool AreSameParticipant(string? firstUserId, string? firstEmail, string? secondUserId, string? secondEmail)
    {
        if (!string.IsNullOrEmpty(firstUserId) && string.Equals(firstUserId, secondUserId, StringComparison.Ordinal))
        {
            return true;
        }

        var normalizedFirstEmail = NormalizeEmail(firstEmail);
        var normalizedSecondEmail = NormalizeEmail(secondEmail);

        if (!string.IsNullOrEmpty(normalizedFirstEmail) &&
            !string.IsNullOrEmpty(normalizedSecondEmail) &&
            string.Equals(normalizedFirstEmail, normalizedSecondEmail, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static string? NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

    private static bool EmailEquals(string? email, string normalizedEmail) =>
        string.Equals(NormalizeEmail(email), normalizedEmail, StringComparison.Ordinal);

    private static async Task UpdateEventParticipantReferencesAsync(ApplicationDbContext context, int eventId, string userId, string? normalizedEmail)
    {
        if (string.IsNullOrEmpty(normalizedEmail))
        {
            return;
        }

        var giftExchanges = await context.GiftExchanges
            .Where(ge => ge.EventId == eventId && !ge.Deleted)
            .Where(ge =>
                (ge.GiverId == null && ge.GiverEmail != null && EF.Functions.ILike(ge.GiverEmail, normalizedEmail)) ||
                (ge.ReceiverId == null && ge.ReceiverEmail != null && EF.Functions.ILike(ge.ReceiverEmail, normalizedEmail)))
            .ToListAsync();

        var pairingRules = await context.CustomPairingRules
            .Where(rule => rule.EventId == eventId && !rule.Deleted)
            .Where(rule =>
                (rule.SourceUserId == null && rule.SourceInviteeEmail != null && EF.Functions.ILike(rule.SourceInviteeEmail, normalizedEmail)) ||
                (rule.TargetUserId == null && rule.TargetInviteeEmail != null && EF.Functions.ILike(rule.TargetInviteeEmail, normalizedEmail)))
            .ToListAsync();

        var updated = false;

        foreach (var exchange in giftExchanges)
        {
            if (exchange.GiverId == null && EmailEquals(exchange.GiverEmail, normalizedEmail))
            {
                exchange.GiverId = userId;
                exchange.UpdatedOn = DateTimeOffset.UtcNow;
                updated = true;
            }

            if (exchange.ReceiverId == null && EmailEquals(exchange.ReceiverEmail, normalizedEmail))
            {
                exchange.ReceiverId = userId;
                exchange.UpdatedOn = DateTimeOffset.UtcNow;
                updated = true;
            }
        }

        foreach (var rule in pairingRules)
        {
            if (rule.SourceUserId == null && EmailEquals(rule.SourceInviteeEmail, normalizedEmail))
            {
                rule.SourceUserId = userId;
                rule.UpdatedOn = DateTimeOffset.UtcNow;
                updated = true;
            }

            if (rule.TargetUserId == null && EmailEquals(rule.TargetInviteeEmail, normalizedEmail))
            {
                rule.TargetUserId = userId;
                rule.UpdatedOn = DateTimeOffset.UtcNow;
                updated = true;
            }
        }

        if (updated)
        {
            await context.SaveChangesAsync();
        }
    }

    public async Task<GiftExchangeModel?> GetMyGiftExchangeAsync(int eventId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with id {eventId} not found");

        if (!IsEventMember(eventEntity, userId))
        {
            throw new UnauthorizedAccessException("You must be part of this event.");
        }

        var giftExchange = await context.GiftExchanges
            .AsNoTracking()
            .Include(ge => ge.Receiver)
            .Include(ge => ge.ReceiverParticipant)
            .Include(ge => ge.Giver)
            .FirstOrDefaultAsync(ge => ge.EventId == eventId && ge.GiverId == userId && !ge.Deleted);

        return giftExchange?.ToModel();
    }

    public async Task<EventModel> RevealGiftExchangeByPublicIdAsync(string eventPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var eventId = await context.Events
            .Where(e => e.PublicId == eventPublicId && !e.Deleted)
            .Select(e => (int?)e.Id)
            .FirstOrDefaultAsync()
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");
        await using var lockTransaction = await LockEventRowAsync(context, eventId);

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .FirstAsync(e => e.Id == eventId);

        ValidateEventCreatorPermission(eventEntity, ownerId);

        if (!eventEntity.IsGiftExchange || !eventEntity.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("There are no drawn names to reveal.");
        }

        if (eventEntity.Date > DateTimeOffset.UtcNow)
        {
            throw new InvalidOperationException("Assignments can be revealed once the event date has passed.");
        }

        if (!eventEntity.AssignmentsRevealedOn.HasValue)
        {
            eventEntity.AssignmentsRevealedOn = DateTimeOffset.UtcNow;
            eventEntity.UpdatedOn = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
        }

        if (lockTransaction is not null)
        {
            await lockTransaction.CommitAsync();
        }

        return await GetEventAsync(eventEntity.Id);
    }

    public async Task<IEnumerable<RevealedPairingModel>> GetRevealedPairingsByPublicIdAsync(string eventPublicId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var eventEntity = await context.Events
            .AsNoTracking()
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        if (!IsEventMember(eventEntity, userId))
        {
            throw new UnauthorizedAccessException("You must be part of this event.");
        }

        if (!eventEntity.AssignmentsRevealedOn.HasValue)
        {
            return [];
        }

        var pairings = await context.GiftExchanges
            .AsNoTracking()
            .Where(ge => ge.EventId == eventEntity.Id && !ge.Deleted)
            .Select(ge => new
            {
                GiverUserName = ge.Giver != null ? ge.Giver.UserName : ge.GiverParticipant != null && ge.GiverParticipant.User != null ? ge.GiverParticipant.User.UserName : null,
                GiverGuestName = ge.GiverParticipant != null ? ge.GiverParticipant.GuestDisplayName : null,
                ReceiverUserName = ge.Receiver != null ? ge.Receiver.UserName : ge.ReceiverParticipant != null && ge.ReceiverParticipant.User != null ? ge.ReceiverParticipant.User.UserName : null,
                ReceiverGuestName = ge.ReceiverParticipant != null ? ge.ReceiverParticipant.GuestDisplayName : null
            })
            .ToListAsync();

        // Account handles and participant-provided names are safe to share; email-only guests stay anonymous.
        return pairings
            .Select(p => new RevealedPairingModel(
                PublicDisplayName.ForGiftRecipient(p.GiverUserName, p.GiverGuestName),
                PublicDisplayName.ForGiftRecipient(p.ReceiverUserName, p.ReceiverGuestName)))
            .OrderBy(p => p.GiverName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<GiftExchangeModel?> GetMyGiftExchangeByPublicIdAsync(string eventPublicId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await GetMyGiftExchangeAsync(eventEntity.Id, userId);
    }

    public async Task<GiftExchangeModel> OpenGiftExchangeMatchAsync(string eventPublicId, string assignmentPublicId, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventId = await context.Events
            .Where(e => e.PublicId == eventPublicId && !e.Deleted)
            .Select(e => (int?)e.Id)
            .FirstOrDefaultAsync()
            ?? throw new KeyNotFoundException("This event is no longer available.");
        await using var lockTransaction = await LockEventRowAsync(context, eventId);
        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .SingleAsync(e => e.Id == eventId);
        if (eventEntity.Deleted || !IsEventMember(eventEntity, userId))
        {
            throw new UnauthorizedAccessException("You must be part of this event.");
        }

        var assignment = await context.GiftExchanges
            .Include(ge => ge.Receiver)
            .Include(ge => ge.ReceiverParticipant)
            .Include(ge => ge.Giver)
            .FirstOrDefaultAsync(ge => ge.EventId == eventId && ge.GiverId == userId &&
                ge.PublicId == assignmentPublicId && !ge.Deleted)
            ?? throw new InvalidOperationException("Your assignment changed. Reload your match.");
        if (!assignment.MatchOpenedOn.HasValue)
        {
            assignment.MatchOpenedOn = DateTimeOffset.UtcNow;
            assignment.UpdatedOn = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
            await context.Entry(assignment).ReloadAsync();
        }
        if (lockTransaction is not null)
        {
            await lockTransaction.CommitAsync();
        }
        return assignment.ToModel();
    }

    public async Task<IEnumerable<CustomPairingRuleModel>> GetPairingRulesAsync(int eventId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var rules = await context.CustomPairingRules
            .AsNoTracking()
            .Include(pr => pr.SourceUser)
            .Include(pr => pr.TargetUser)
            .Where(pr => pr.EventId == eventId && !pr.Deleted)
            .ToListAsync();

        return rules.Select(entity => entity.ToModel()).ToList();
    }

    public async Task<IEnumerable<CustomPairingRuleModel>> GetPairingRulesByPublicIdAsync(string eventPublicId, string requestorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        ValidateEventCreatorPermission(eventEntity, requestorId);
        return await GetPairingRulesAsync(eventEntity.Id);
    }

    private static void RemoveParticipantEmails(EventModel eventModel, bool isOwner)
    {
        if (isOwner)
        {
            return;
        }

        if (eventModel.CreatedBy is not null)
        {
            eventModel.CreatedBy.Email = string.Empty;
        }

        foreach (var eventUser in eventModel.EventUsers ?? [])
        {
            eventUser.InviteeEmail = null;
            if (eventUser.User is not null)
            {
                eventUser.User.Email = string.Empty;
            }
        }

        RemoveWishlistOwnerEmails(eventModel.EventWishlists, false);
    }

    private static void RemoveWishlistOwnerEmails(
        IEnumerable<WishlistModel>? wishlists,
        bool isEventOwner)
    {
        if (isEventOwner || wishlists is null)
        {
            return;
        }

        foreach (var wishlist in wishlists)
        {
            if (wishlist.Owner is not null)
            {
                wishlist.Owner.Email = string.Empty;
            }
        }
    }

    public async Task<CustomPairingRuleModel> AddPairingRuleAsync(int eventId, CustomPairingRuleModel rule, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
                .ThenInclude(eu => eu.User)
            .FirstOrDefaultAsync(e => e.Id == eventId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with id {eventId} not found");

        ValidateEventCreatorPermission(eventEntity, ownerId);

        if (eventEntity.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("Cannot add pairing rules after names have been drawn.");
        }

        var participants = BuildGiftExchangeParticipants(eventEntity);
        rule.SourceInviteeEmail = NormalizeEmail(rule.SourceInviteeEmail);
        rule.TargetInviteeEmail = NormalizeEmail(rule.TargetInviteeEmail);

        if (!HasParticipantIdentifier(rule.SourceUserId, rule.SourceInviteeEmail))
        {
            throw new InvalidOperationException("Select the first participant for this rule.");
        }

        if (!HasParticipantIdentifier(rule.TargetUserId, rule.TargetInviteeEmail))
        {
            throw new InvalidOperationException("Select the second participant for this rule.");
        }

        if (AreSameParticipant(rule.SourceUserId, rule.SourceInviteeEmail, rule.TargetUserId, rule.TargetInviteeEmail))
        {
            throw new InvalidOperationException("Participants in an exclusion rule must be different.");
        }

        if (!ParticipantExists(participants, rule.SourceUserId, rule.SourceInviteeEmail) ||
            !ParticipantExists(participants, rule.TargetUserId, rule.TargetInviteeEmail))
        {
            throw new InvalidOperationException("Participants must belong to this event.");
        }

        await using var transaction = await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(20311, {eventId})");

        var existingRules = await context.CustomPairingRules
            .Where(existingRule => existingRule.EventId == eventId && !existingRule.Deleted)
            .ToListAsync();
        var existingRule = existingRules.FirstOrDefault(existingRule => PairingRulesMatch(existingRule, rule));
        if (existingRule is not null)
        {
            await transaction.CommitAsync();
            return existingRule.ToModel();
        }

        var ruleEntity = rule.ToEntity(eventId);
        ruleEntity.CreatedOn = DateTimeOffset.UtcNow;
        ruleEntity.UpdatedOn = DateTimeOffset.UtcNow;

        context.CustomPairingRules.Add(ruleEntity);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();

        return ruleEntity.ToModel();
    }

    internal static bool PairingRulesMatch(CustomPairingRule existingRule, CustomPairingRuleModel requestedRule) =>
        string.Equals(existingRule.SourceUserId, requestedRule.SourceUserId, StringComparison.Ordinal) &&
        string.Equals(existingRule.SourceInviteeEmail, requestedRule.SourceInviteeEmail, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(existingRule.TargetUserId, requestedRule.TargetUserId, StringComparison.Ordinal) &&
        string.Equals(existingRule.TargetInviteeEmail, requestedRule.TargetInviteeEmail, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(existingRule.RuleType, requestedRule.RuleType, StringComparison.OrdinalIgnoreCase);

    public async Task<CustomPairingRuleModel> AddPairingRuleByPublicIdAsync(string eventPublicId, CustomPairingRuleModel rule, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await AddPairingRuleAsync(eventEntity.Id, rule, ownerId);
    }

    public async Task<bool> RemovePairingRuleByPublicIdAsync(string rulePublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var ruleId = await context.CustomPairingRules
            .Where(pr => pr.PublicId == rulePublicId && !pr.Deleted)
            .Select(pr => (int?)pr.Id)
            .SingleOrDefaultAsync();

        return ruleId.HasValue && await RemovePairingRuleAsync(ruleId.Value, ownerId);
    }

    public async Task<bool> RemovePairingRuleAsync(int ruleId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var rule = await context.CustomPairingRules
            .Include(pr => pr.Event)
                .ThenInclude(e => e.CreatedBy)
            .FirstOrDefaultAsync(pr => pr.Id == ruleId && !pr.Deleted);

        if (rule == null)
        {
            return false;
        }

        ValidateEventCreatorPermission(rule.Event, ownerId);

        if (rule.Event.NamesDrawnOn.HasValue)
        {
            throw new InvalidOperationException("Cannot remove pairing rules after names have been drawn.");
        }

        rule.Deleted = true;
        rule.UpdatedOn = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync();

        return true;
    }
}