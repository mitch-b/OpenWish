using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenWish.Application.Converters;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;
using static OpenWish.Application.Services.EventAccess;

namespace OpenWish.Application.Services;

public class GiftExchangeService(
    IServiceScopeFactory scopeFactory,
    INotificationService notificationService,
    IAppEmailSender emailSender,
    IOptions<OpenWishSettings> openWishSettings,
    ILogger<GiftExchangeService> logger) : IGiftExchangeService
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly INotificationService _notificationService = notificationService;
    private readonly IAppEmailSender _emailSender = emailSender;
    private readonly string? _baseUri = openWishSettings.Value.BaseUri;
    private readonly ILogger<GiftExchangeService> _logger = logger;

    public async Task<EventModel> DrawNamesByPublicIdAsync(string eventPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await DrawNamesAsync(eventEntity.Id, ownerId);
    }

    private async Task<EventModel> DrawNamesAsync(int eventId, string ownerId)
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

    public async Task<EventModel> ResetGiftExchangeByPublicIdAsync(string eventPublicId, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await ResetGiftExchangeAsync(eventEntity.Id, ownerId);
    }

    private async Task<EventModel> ResetGiftExchangeAsync(int eventId, string ownerId)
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

    private async Task<GiftExchangeModel?> GetMyGiftExchangeAsync(int eventId, string userId)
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

    private async Task<IEnumerable<CustomPairingRuleModel>> GetPairingRulesAsync(int eventId)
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

    public async Task<CustomPairingRuleModel> AddPairingRuleByPublicIdAsync(string eventPublicId, CustomPairingRuleModel rule, string ownerId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var eventEntity = await context.Events
            .FirstOrDefaultAsync(e => e.PublicId == eventPublicId && !e.Deleted)
            ?? throw new KeyNotFoundException($"Event with publicId {eventPublicId} not found");

        return await AddPairingRuleAsync(eventEntity.Id, rule, ownerId);
    }

    private async Task<CustomPairingRuleModel> AddPairingRuleAsync(int eventId, CustomPairingRuleModel rule, string ownerId)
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

    private async Task<bool> RemovePairingRuleAsync(int ruleId, string ownerId)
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

    private async Task<EventModel> GetEventAsync(int id)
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
}