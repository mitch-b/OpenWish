using OpenWish.Data.Entities;
using OpenWish.Shared.Models;

namespace OpenWish.Application.Converters;

internal static class EventConverters
{
    public static EventModel ToModel(this Event @event) => new EventModel
    {
        Id = @event.Id,
        PublicId = @event.PublicId,
        Deleted = @event.Deleted,
        RowVersion = @event.RowVersion?.ToArray() ?? [],
        CreatedOn = @event.CreatedOn,
        UpdatedOn = @event.UpdatedOn,
        Name = @event.Name,
        Date = @event.Date,
        Description = @event.Description,
        CreatedBy = @event.CreatedBy.ToModel(),
        CopiedFromEventPublicId = @event.CopiedFromEvent?.PublicId,
        CopiedFromEventName = @event.CopiedFromEvent?.Name,
        IsRecurring = @event.IsRecurring,
        Budget = @event.Budget,
        IsGiftExchange = @event.IsGiftExchange,
        GiftExchangeStyle = @event.GiftExchangeStyle,
        UseGiftBoxReveal = @event.UseGiftBoxReveal,
        AllowGuestParticipants = @event.AllowGuestParticipants,
        NamesDrawnOn = @event.NamesDrawnOn,
        AssignmentsRevealedOn = @event.AssignmentsRevealedOn,
        Tags = (@event.Tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries),
        EventUsers = @event.EventUsers?.Select(user => user.ToModel()).ToList() ?? [],
        EventWishlists = @event.EventWishlists?.Select(wishlist => wishlist.ToModel()).ToList() ?? [],
        GiftExchanges = @event.GiftExchanges?.Select(exchange => exchange.ToModel()).ToList() ?? [],
        PairingRules = @event.PairingRules?.Select(rule => rule.ToModel()).ToList() ?? []
    };

    public static Event ToEntity(this EventModel model, ApplicationUser creator)
    {
        var @event = new Event { Name = model.Name, CreatedBy = creator };
        model.ApplyTo(@event);
        return @event;
    }

    public static void ApplyTo(this EventModel model, Event @event)
    {
        @event.Name = model.Name;
        @event.Date = model.Date.ToUniversalTime();
        @event.Description = model.Description;
        @event.IsRecurring = model.IsRecurring;
        @event.Budget = model.Budget;
        @event.IsGiftExchange = model.IsGiftExchange;
        @event.GiftExchangeStyle = model.GiftExchangeStyle!;
        @event.UseGiftBoxReveal = model.UseGiftBoxReveal.GetValueOrDefault();
        @event.AllowGuestParticipants = model.AllowGuestParticipants.GetValueOrDefault();
        @event.Tags = model.Tags is null ? null : string.Join(',', model.Tags);
        @event.RowVersion = model.RowVersion?.ToArray() ?? [];
    }

    public static EventUserModel ToModel(this EventUser participant) => new EventUserModel
    {
        EventId = participant.EventId,
        UserId = participant.UserId,
        User = participant.User.ToModel(),
        InviteeEmail = participant.InviteeEmail,
        GuestDisplayName = participant.GuestDisplayName,
        HasGuestAccess = participant.GuestTokenHash != null,
        GuestEmailSentOn = participant.GuestEmailSentOn,
        GuestAccessExpiresOn = participant.GuestAccessExpiresOn,
        InvitationDate = participant.InvitationDate,
        Status = participant.Status,
        IsAccepted = participant.IsAccepted,
        Role = participant.Role
    }.WithEntityFields(participant);

    public static GiftExchangeModel ToModel(this GiftExchange exchange) => new GiftExchangeModel
    {
        EventId = exchange.EventId,
        GiverId = exchange.GiverId,
        GiverEmail = exchange.GiverEmail,
        Giver = exchange.Giver.ToModel(),
        ReceiverId = exchange.ReceiverId,
        ReceiverEmail = exchange.ReceiverEmail,
        ReceiverDisplayName = PublicDisplayName.ForGiftRecipient(exchange.Receiver?.UserName, exchange.ReceiverParticipant?.GuestDisplayName),
        Receiver = exchange.Receiver.ToModel(),
        IsAnonymous = exchange.IsAnonymous,
        ReceiverPreferences = exchange.ReceiverPreferences,
        Budget = exchange.Budget,
        MatchOpenedOn = exchange.MatchOpenedOn
    }.WithEntityFields(exchange);

    public static CustomPairingRuleModel ToModel(this CustomPairingRule rule) => new CustomPairingRuleModel
    {
        EventId = rule.EventId,
        SourceUserId = rule.SourceUserId,
        SourceInviteeEmail = rule.SourceInviteeEmail,
        SourceUser = rule.SourceUser.ToModel(),
        TargetUserId = rule.TargetUserId,
        TargetInviteeEmail = rule.TargetInviteeEmail,
        TargetUser = rule.TargetUser.ToModel(),
        RuleType = rule.RuleType,
        RuleDescription = rule.RuleDescription
    }.WithEntityFields(rule);

    public static CustomPairingRule ToEntity(this CustomPairingRuleModel model, int eventId)
    {
        var rule = new CustomPairingRule
        {
            Id = model.Id,
            Deleted = model.Deleted,
            RowVersion = model.RowVersion?.ToArray() ?? [],
            EventId = eventId,
            SourceUserId = model.SourceUserId,
            SourceInviteeEmail = model.SourceInviteeEmail,
            TargetUserId = model.TargetUserId,
            TargetInviteeEmail = model.TargetInviteeEmail,
            RuleType = model.RuleType,
            RuleDescription = model.RuleDescription!
        };

        if (!string.IsNullOrEmpty(model.PublicId))
        {
            rule.PublicId = model.PublicId;
        }

        return rule;
    }
}