namespace OpenWish.Data.Entities;

public class ItemReservation : BaseEntity
{
    public int WishlistItemId { get; set; }
    public WishlistItem? WishlistItem { get; set; }

    public string? UserId { get; set; }
    public string? GuestBrowserHash { get; set; }
    public string? GuestDisplayName { get; set; }
    public ApplicationUser? User { get; set; }

    public DateTimeOffset ReservationDate { get; set; }
    public bool IsAnonymous { get; set; }

    /// <summary>Set when the reserver has bought the gift. Only public guest purchases are shared with other shoppers.</summary>
    public DateTimeOffset? PurchasedOn { get; set; }

    /// <summary>Set when the reserver has wrapped a bought gift. Private to the reserver, like <see cref="PurchasedOn"/>.</summary>
    public DateTimeOffset? WrappedOn { get; set; }
}