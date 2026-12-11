namespace OpenWish.Data.Entities;

public class WishlistItem : BaseEntity
{
    public required string Name { get; set; }
    public string? Url { get; set; }
    public string? Image { get; set; }
    public string? Description { get; set; }
    public decimal? Price { get; set; }
    public string? PriceCurrency { get; set; }
    public string? WhereToBuy { get; set; }
    public int WishlistId { get; set; }
    public Wishlist? Wishlist { get; set; }
    public bool IsPrivate { get; set; } // Indicates if the item is private
    public int? Priority { get; set; } // Priority level (e.g., 1 = High, 2 = Medium, 3 = Low)
    public ICollection<Comment>? Comments { get; set; } // Comments on the item
    public ICollection<ItemReaction>? Reactions { get; set; } // Reactions to the item
    public int? OrderIndex { get; set; } // Determines the order of items in the wishlist
    public bool IsPinned { get; set; }
    public bool IsHiddenFromOwner { get; set; } // Indicates if collaborative item is hidden from the wishlist owner
    public string? CreationRequestHash { get; set; }
    public DateTimeOffset? ReceivedOn { get; set; } // Set when the owner marks the idea as received after the occasion
    public DateTimeOffset? ArchivedOn { get; set; } // Set when the owner archives the idea; hidden from everyone else

    // Set when a connected app added the idea; the name is a snapshot so it survives disconnecting.
    public int? SourceConnectionId { get; set; }
    public IntegrationConnection? SourceConnection { get; set; }
    public string? SourceAppName { get; set; }
    public string? ExternalId { get; set; }
}