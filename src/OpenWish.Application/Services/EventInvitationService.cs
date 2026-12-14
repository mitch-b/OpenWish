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

public class EventInvitationService(
    IServiceScopeFactory scopeFactory,
    INotificationService notificationService,
    IAppEmailSender emailSender,
    IOptions<OpenWishSettings> openWishSettings,
    ILogger<EventInvitationService> logger) : IEventInvitationService
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly INotificationService _notificationService = notificationService;
    private readonly IAppEmailSender _emailSender = emailSender;
    private readonly string? _baseUri = openWishSettings.Value.BaseUri;
    private readonly ILogger<EventInvitationService> _logger = logger;

    public async Task<EventUserModel> InviteUserToEventByPublicIdAsync(string eventPublicId, string inviterId, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await InviteUserToEventAsync(eventEntity.Id, inviterId, userId);
    }

    private async Task<EventUserModel> InviteUserToEventAsync(int eventId, string inviterId, string userId)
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

    public async Task<EventUserModel> InviteByEmailToEventByPublicIdAsync(string eventPublicId, string inviterId, string email)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await InviteByEmailToEventAsync(eventEntity.Id, inviterId, email);
    }

    private async Task<EventUserModel> InviteByEmailToEventAsync(int eventId, string inviterId, string email)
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

    private async Task<IEnumerable<EventUserModel>> GetEventInvitationsAsync(int eventId)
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

    public async Task<bool> CancelEventInvitationByPublicIdAsync(string eventUserPublicId, string inviterId)
    {
        var eventUserId = await FindEventUserIdByPublicIdAsync(eventUserPublicId);
        return eventUserId.HasValue && await CancelEventInvitationAsync(eventUserId.Value, inviterId);
    }

    private async Task<bool> CancelEventInvitationAsync(int eventUserId, string inviterId)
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

    public async Task<bool> ResendEventInvitationByPublicIdAsync(string eventUserPublicId, string inviterId)
    {
        var eventUserId = await FindEventUserIdByPublicIdAsync(eventUserPublicId);
        return eventUserId.HasValue && await ResendEventInvitationAsync(eventUserId.Value, inviterId);
    }

    private async Task<bool> ResendEventInvitationAsync(int eventUserId, string inviterId)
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

    private async Task<int?> FindEventUserIdByPublicIdAsync(string eventUserPublicId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.EventUsers
            .Where(eu => eu.PublicId == eventUserPublicId && !eu.Deleted)
            .Select(eu => (int?)eu.Id)
            .SingleOrDefaultAsync();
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

    private static bool EmailEquals(string? email, string normalizedEmail) =>
        string.Equals(NormalizeEmail(email), normalizedEmail, StringComparison.Ordinal);
}