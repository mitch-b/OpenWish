using System.Text.Json.Serialization;

namespace OpenWish.Shared.Models;

public class WishlistItemModel : BaseEntityModel
{
    public string Name { get; set; }
    public string? Url { get; set; }
    public string? Image { get; set; }
    public string? Description { get; set; }
    public decimal? Price { get; set; }
    public string? PriceCurrency { get; set; }
    public string? WhereToBuy { get; set; }
    [JsonIgnore]
    public int WishlistId { get; set; }
    public bool IsPrivate { get; set; } // Indicates if the item is private
    public int? Priority { get; set; } // Priority level (e.g., 1 = High, 2 = Medium, 3 = Low)
    public ICollection<ItemCommentModel> Comments { get; set; } = [];
    public ICollection<ItemReservationModel> Reservations { get; set; } = [];
    public int? OrderIndex { get; set; } // Determines the order of items in the wishlist
    public bool IsPinned { get; set; }
    public bool IsHiddenFromOwner { get; set; } // Indicates if collaborative item is hidden from the wishlist owner
    public DateTimeOffset? ReceivedOn { get; set; } // Set when the owner marked the idea as received
    public DateTimeOffset? ArchivedOn { get; set; } // Set when the owner archived the idea
    public string? SourceAppName { get; set; } // Connected app that added the idea, if any; set by the server only
}