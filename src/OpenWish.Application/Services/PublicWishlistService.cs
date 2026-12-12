using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OpenWish.Data;
using OpenWish.Data.Entities;

namespace OpenWish.Application.Services;

public sealed class PublicWishlistService(IDbContextFactory<ApplicationDbContext> contextFactory)
{
    internal const int GuestNameMaxLength = 80;

    public static string CreateToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static string? BrowserHash(string? credential) =>
        IsToken(credential) ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(credential!))) : null;

    public async Task<PublicWishlistView?> GetAsync(
        string token, string? userId, bool showShopping, string? browserHash)
    {
        if (!IsToken(token))
        {
            return null;
        }

        await using var context = await contextFactory.CreateDbContextAsync();
        var wishlist = await SharedList(context, token).AsNoTracking().SingleOrDefaultAsync();
        if (wishlist is null)
        {
            return null;
        }

        var items = await ShareableItems(context, wishlist.Id)
            .OrderByDescending(i => i.IsPinned)
            .ThenBy(i => i.OrderIndex)
            .ThenBy(i => i.Id)
            .Select(i => new PublicWishlistIdea(
                i.PublicId, i.Name, i.Description, i.Url, i.Image, i.Price, i.WhereToBuy, i.PriceCurrency))
            .ToListAsync();

        var isOwner = userId == wishlist.OwnerId;
        if (!showShopping || isOwner)
        {
            return new PublicWishlistView(wishlist.Name, wishlist.Icon, items, isOwner, null);
        }

        var claims = await (
            from reservation in context.ItemReservations
            join item in ShareableItems(context, wishlist.Id) on reservation.WishlistItemId equals item.Id
            where !reservation.Deleted
            orderby reservation.Id
            select new
            {
                ItemPublicId = item.PublicId,
                reservation.GuestDisplayName,
                reservation.GuestBrowserHash,
                reservation.PurchasedOn
            }).ToListAsync();
        var statuses = claims.DistinctBy(c => c.ItemPublicId).ToDictionary(c => c.ItemPublicId, c => new PublicWishlistClaim(
            IsGuest: c.GuestBrowserHash is not null,
            IsMine: c.GuestBrowserHash is not null && c.GuestBrowserHash == browserHash,
            IsBought: c.GuestBrowserHash is not null && c.PurchasedOn is not null,
            c.GuestDisplayName));

        return new PublicWishlistView(wishlist.Name, wishlist.Icon, items, false,
            new PublicWishlistShopping(wishlist.AllowGuestReservations, wishlist.AllowGuestPurchases, statuses));
    }

    public async Task<PublicWishlistActionResult> ApplyAsync(
        string token, string itemPublicId, string? userId, string? browserHash,
        PublicWishlistAction action, string? guestName = null)
    {
        if (!IsToken(token))
        {
            return PublicWishlistActionResult.Unavailable;
        }

        if (browserHash is null)
        {
            return PublicWishlistActionResult.BrowserRequired;
        }

        await using var context = await contextFactory.CreateDbContextAsync();
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        // Hold the list settings and the item stable across both authorization and the write. NO KEY UPDATE
        // still blocks settings changes but lets foreign-key checks from other writers share the row.
        var lists = transaction is not null
            ? context.Wishlists.FromSql(
                $"""SELECT * FROM "Wishlists" WHERE "PublicShareToken" = {token} FOR NO KEY UPDATE""")
            : context.Wishlists.AsQueryable();
        var wishlist = await lists.SingleOrDefaultAsync(w =>
            w.PublicShareToken == token && !w.Deleted && !w.IsArchived && !w.IsPrivate && !w.IsFriendsOnly);
        if (wishlist is null || userId == wishlist.OwnerId)
        {
            return PublicWishlistActionResult.Unavailable;
        }

        var itemId = await ShareableItems(context, wishlist.Id)
            .Where(item => item.PublicId == itemPublicId)
            .Select(item => (int?)item.Id)
            .SingleOrDefaultAsync();
        var item = itemId is null
            ? null
            : await WishlistService.GetWishlistItemForUpdateAsync(context, wishlist.Id, itemId.Value);
        if (item is null || item.Deleted || item.IsPrivate || item.IsHiddenFromOwner ||
            item.ReceivedOn is not null || item.ArchivedOn is not null)
        {
            return PublicWishlistActionResult.Unavailable;
        }

        var claim = await context.ItemReservations
            .FirstOrDefaultAsync(r => r.WishlistItemId == item.Id && !r.Deleted);
        var now = DateTimeOffset.UtcNow;
        if (action == PublicWishlistAction.Reserve)
        {
            if (!wishlist.AllowGuestReservations)
            {
                return PublicWishlistActionResult.ActionDisabled;
            }

            if (claim is not null)
            {
                return claim.GuestBrowserHash == browserHash
                    ? PublicWishlistActionResult.Success
                    : PublicWishlistActionResult.AlreadyTaken;
            }

            guestName = guestName?.Trim();
            if (guestName is { Length: > GuestNameMaxLength } || guestName?.Any(IsUnsafeNameCharacter) == true)
            {
                return PublicWishlistActionResult.InvalidName;
            }

            context.ItemReservations.Add(new ItemReservation
            {
                WishlistItemId = item.Id,
                IsAnonymous = true,
                GuestBrowserHash = browserHash,
                GuestDisplayName = string.IsNullOrEmpty(guestName) ? null : guestName,
                ReservationDate = now,
                CreatedOn = now,
                UpdatedOn = now
            });
        }
        else
        {
            if (claim is null || claim.GuestBrowserHash != browserHash)
            {
                return PublicWishlistActionResult.NotYourClaim;
            }

            switch (action)
            {
                case PublicWishlistAction.Buy when wishlist.AllowGuestReservations && wishlist.AllowGuestPurchases:
                    claim.PurchasedOn ??= now;
                    break;
                case PublicWishlistAction.UndoBuy:
                    claim.PurchasedOn = null;
                    break;
                case PublicWishlistAction.Cancel when claim.PurchasedOn is null:
                    claim.Deleted = true;
                    break;
                case PublicWishlistAction.Cancel:
                    return PublicWishlistActionResult.UndoBuyFirst;
                default:
                    return PublicWishlistActionResult.ActionDisabled;
            }

            claim.UpdatedOn = now;
        }

        await context.SaveChangesAsync();
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        return PublicWishlistActionResult.Success;
    }

    // Control and bidirectional override characters could hide or reorder the name other shoppers see.
    private static bool IsUnsafeNameCharacter(char c) =>
        char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F';

    private static bool IsToken(string? token) => token is { Length: 64 } && token.All(char.IsAsciiHexDigit);

    private static IQueryable<Wishlist> SharedList(ApplicationDbContext context, string token) =>
        context.Wishlists.Where(w =>
            w.PublicShareToken == token && !w.Deleted && !w.IsArchived && !w.IsPrivate && !w.IsFriendsOnly);

    private static IQueryable<WishlistItem> ShareableItems(ApplicationDbContext context, int wishlistId) =>
        context.WishlistItems.Where(i =>
            i.WishlistId == wishlistId && !i.Deleted && !i.IsPrivate && !i.IsHiddenFromOwner &&
            i.ReceivedOn == null && i.ArchivedOn == null);
}

public sealed record PublicWishlistIdea(
    string PublicId, string Name, string? Description, string? Url, string? Image,
    decimal? Price, string? WhereToBuy, string? PriceCurrency = null);

public sealed record PublicWishlistView(
    string Name, string? Icon, IReadOnlyList<PublicWishlistIdea> Items, bool IsOwner, PublicWishlistShopping? Shopping);

public sealed record PublicWishlistShopping(
    bool CanReserve, bool CanBuy, IReadOnlyDictionary<string, PublicWishlistClaim> Claims);

public sealed record PublicWishlistClaim(bool IsGuest, bool IsMine, bool IsBought, string? GuestDisplayName);

public enum PublicWishlistAction { Reserve, Buy, UndoBuy, Cancel }

public enum PublicWishlistActionResult
{
    Success,
    Unavailable,
    BrowserRequired,
    AlreadyTaken,
    NotYourClaim,
    InvalidName,
    ActionDisabled,
    UndoBuyFirst
}