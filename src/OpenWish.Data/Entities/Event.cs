namespace OpenWish.Data.Entities;

public class Event : BaseEntity
{
    public Event()
    {
        EventUsers = new List<EventUser>();
        EventWishlists = new List<Wishlist>();
        GiftExchanges = new List<GiftExchange>();
        PairingRules = new List<CustomPairingRule>();
    }

    public required string Name { get; set; }
    public DateTimeOffset Date { get; set; }
    public string? Description { get; set; }
    public required ApplicationUser CreatedBy { get; set; } // Creator of the event
    public ICollection<EventUser> EventUsers { get; set; } // Users invited to the event
    public ICollection<Wishlist> EventWishlists { get; set; } // Wishlists tied to the event
    public Event? CopiedFromEvent { get; set; } // Reference to a past event if copied
    public Event? AvoidPairingsFromEvent { get; set; } // Past exchange whose matches the next draw must not repeat
    public bool IsRecurring { get; set; } // Indicates if the event is recurring
    public string? BudgetCurrency { get; set; }
    public decimal? Budget { get; set; } // Budget for the event
    public bool IsGiftExchange { get; set; } // Indicates if this event has Gift Exchange
    public string GiftExchangeStyle { get; set; } = "GiftExchange";
    public bool UseGiftBoxReveal { get; set; }
    public bool AllowGuestParticipants { get; set; }
    public ICollection<GiftExchange> GiftExchanges { get; set; } // Gift Exchange pairings for the event
    public DateTimeOffset? NamesDrawnOn { get; set; } // Timestamp when names were drawn for gift exchange
    public DateTimeOffset? AssignmentsRevealedOn { get; set; } // Set when the organizer shares who drew whom after the occasion
    public string? Tags { get; set; } // Event-specific tags
    public ICollection<CustomPairingRule> PairingRules { get; set; } // Custom rules for pairing participants
}