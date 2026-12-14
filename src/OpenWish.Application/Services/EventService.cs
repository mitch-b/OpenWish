using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenWish.Application.Converters;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;
using static OpenWish.Application.Services.EventAccess;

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

    public async Task<EventModel> UpdateEventByPublicIdAsync(string publicId, EventModel evt, string requestorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existingEvent = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == publicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {publicId} not found");

        return await UpdateEventAsync(existingEvent.Id, evt, requestorId);
    }

    private async Task<EventModel> UpdateEventAsync(int id, EventModel eventModel, string requestorId)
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

    public async Task DeleteEventByPublicIdAsync(string publicId, string requestorId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existingEvent = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == publicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {publicId} not found");

        await DeleteEventAsync(existingEvent.Id, requestorId);
    }

    private async Task DeleteEventAsync(int id, string requestorId)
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

    public async Task<bool> AddUserToEventByPublicIdAsync(
        string eventPublicId,
        string userId,
        string requestorId,
        string role = "Participant")
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .Include(e => e.CreatedBy)
            .Include(e => e.EventUsers)
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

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
                EventId = eventEntity.Id,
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

    private async Task<bool> RemoveUserFromEventAsync(int eventId, string userId, string requestorId)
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

    public async Task<IEnumerable<WishlistModel>> GetEventWishlistsByPublicIdAsync(string eventPublicId, string? requestingUserId = null)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await GetEventWishlistsAsync(eventEntity.Id, requestingUserId);
    }

    private async Task<IEnumerable<WishlistModel>> GetEventWishlistsAsync(int eventId, string? requestingUserId = null)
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

    public async Task<WishlistModel> CreateEventWishlistByPublicIdAsync(string eventPublicId, WishlistModel wishlistModel, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await CreateEventWishlistAsync(eventEntity.Id, wishlistModel, ownerId);
    }

    private async Task<WishlistModel> CreateEventWishlistAsync(int eventId, WishlistModel wishlistModel, string ownerId)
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

    private async Task<WishlistModel> AttachWishlistAsync(int eventId, int wishlistId, string userId)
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

    private async Task<bool> DetachWishlistAsync(int eventId, int wishlistId, string userId)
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
}