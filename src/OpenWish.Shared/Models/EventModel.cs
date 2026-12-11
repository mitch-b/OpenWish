using System.ComponentModel.DataAnnotations;
using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Models;

public class EventModel : BaseEntityModel
{
    [Required(ErrorMessageResourceType = typeof(ValidationText), ErrorMessageResourceName = nameof(ValidationText.EventName))]
    [Display(Name = nameof(ValidationText.DisplayName), ResourceType = typeof(ValidationText))]
    public string Name { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset Date { get; set; }
    public ApplicationUserModel? CreatedBy { get; set; }
    public string? CopiedFromEventPublicId { get; set; } // Only populated for the organizer
    public string? CopiedFromEventName { get; set; } // Only populated for the organizer
    public bool AvoidsPreviousPairings { get; set; } // Only populated for the organizer
    public string? AvoidPairingsFromEventPublicId { get; set; } // Only populated for the organizer
    public string? AvoidPairingsFromEventName { get; set; } // Only populated for the organizer
    public bool IsRecurring { get; set; } // Indicates if the event is recurring
    public string? BudgetCurrency { get; set; }
    [Range(typeof(decimal), "0", "999999999.9999", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true, ErrorMessageResourceType = typeof(ValidationText), ErrorMessageResourceName = nameof(ValidationText.EventBudget))]
    public decimal? Budget { get; set; } // Budget for the event
    public bool IsGiftExchange { get; set; } // Indicates if this event has Gift Exchange
    // Null means an older client omitted the optional field during an update.
    public string? GiftExchangeStyle { get; set; }
    public bool? UseGiftBoxReveal { get; set; }
    public bool? AllowGuestParticipants { get; set; }
    public DateTimeOffset? NamesDrawnOn { get; set; } // Timestamp when names were drawn for gift exchange
    public DateTimeOffset? AssignmentsRevealedOn { get; set; } // Set when the organizer reveals who drew whom after the occasion
    public IEnumerable<string> Tags { get; set; } = [];
    public DateTimeOffset CreatedOn { get; set; }
    public ICollection<EventUserModel> EventUsers { get; set; } // Users invited to the event
    public ICollection<WishlistModel> EventWishlists { get; set; } = []; // Wishlists tied to the event
    public ICollection<GiftExchangeModel> GiftExchanges { get; set; } = []; // Gift Exchange pairings for the event
    public ICollection<CustomPairingRuleModel> PairingRules { get; set; } = []; // Custom rules for pairing participants
}