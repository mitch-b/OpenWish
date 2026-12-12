using OpenWish.Data.Entities;
using OpenWish.Shared.Models;

namespace OpenWish.Application.Converters;

internal static class WishlistConverters
{
    public static WishlistModel ToModel(this Wishlist wishlist) => ToWishlistModel(wishlist);

    private static WishlistModel ToWishlistModel(
        Wishlist wishlist,
        WishlistPermission? sourcePermission = null,
        WishlistPermissionModel? permissionModel = null)
    {
        var model = new WishlistModel
        {
            Name = wishlist.Name,
            Icon = wishlist.Icon,
            OwnerId = wishlist.OwnerId,
            Owner = wishlist.Owner.ToModel(),
            EventId = wishlist.EventId,
            IsCollaborative = wishlist.IsCollaborative,
            IsArchived = wishlist.IsArchived,
            IsPublicByLink = wishlist.PublicShareToken is not null,
            AllowGuestReservations = wishlist.AllowGuestReservations,
            AllowGuestPurchases = wishlist.AllowGuestPurchases,
            IsPrivate = wishlist.IsPrivate,
            IsFriendsOnly = wishlist.IsFriendsOnly,
            Items = wishlist.Items?.Select(item => item.ToModel()).ToList() ?? []
        }.WithEntityFields(wishlist);

        foreach (var permission in wishlist.Permissions ?? [])
        {
            var converted = permission == sourcePermission ? permissionModel! : ToPermissionModel(permission);
            converted.Wishlist = permission.Wishlist == wishlist ? model : null;
            model.Permissions.Add(converted);
        }

        return model;
    }

    public static Wishlist ToEntity(this WishlistModel model, string name, string ownerId)
    {
        var wishlist = new Wishlist { Name = name, OwnerId = ownerId };
        model.ApplyTo(wishlist, name);
        return wishlist;
    }

    public static void ApplyTo(this WishlistModel model, Wishlist wishlist, string name)
    {
        wishlist.Name = name;
        wishlist.Icon = model.Icon;
        wishlist.IsCollaborative = model.IsCollaborative;
        wishlist.IsPrivate = model.IsPrivate;
        wishlist.IsFriendsOnly = model.IsFriendsOnly;
    }

    // The wishlist service loads and filters comments and reservations separately.
    public static WishlistItemModel ToModel(this WishlistItem item) => new WishlistItemModel
    {
        Name = item.Name,
        Url = item.Url,
        Image = item.Image,
        Description = item.Description,
        Price = item.Price,
        PriceCurrency = item.Price.HasValue ? Currencies.Stored(item.PriceCurrency) : null,
        WhereToBuy = item.WhereToBuy,
        WishlistId = item.WishlistId,
        IsPrivate = item.IsPrivate,
        Priority = item.Priority,
        OrderIndex = item.OrderIndex,
        IsPinned = item.IsPinned,
        IsHiddenFromOwner = item.IsHiddenFromOwner,
        ReceivedOn = item.ReceivedOn,
        ArchivedOn = item.ArchivedOn,
        SourceAppName = item.SourceAppName
    }.WithEntityFields(item);

    public static WishlistItem ToEntity(this WishlistItemModel model, int wishlistId)
    {
        var item = new WishlistItem { Name = model.Name, WishlistId = wishlistId };
        model.ApplyTo(item);
        return item;
    }

    public static void ApplyTo(this WishlistItemModel model, WishlistItem item)
    {
        item.Name = model.Name;
        item.Url = model.Url;
        item.Image = model.Image;
        item.Description = model.Description;
        item.Price = model.Price;
        item.WhereToBuy = model.WhereToBuy;
        item.IsPrivate = model.IsPrivate;
        item.Priority = model.Priority;
        item.IsHiddenFromOwner = model.IsHiddenFromOwner;
        item.RowVersion = model.RowVersion?.ToArray() ?? [];
    }

    public static WishlistPermissionModel ToModel(this WishlistPermission permission)
    {
        var model = ToPermissionModel(permission);
        if (permission.Wishlist is { } wishlist)
        {
            model.Wishlist = ToWishlistModel(wishlist, permission, model);
        }

        return model;
    }

    private static WishlistPermissionModel ToPermissionModel(WishlistPermission permission) => new WishlistPermissionModel
    {
        WishlistId = permission.WishlistId,
        UserId = permission.UserId,
        User = permission.User.ToModel(),
        PermissionType = permission.PermissionType,
        InvitationToken = permission.InvitationToken,
        ExpirationDate = permission.ExpirationDate
    }.WithEntityFields(permission);

    public static ItemCommentModel ToModel(this ItemComment comment) => new ItemCommentModel
    {
        Text = comment.Text,
        WishlistItemId = comment.WishlistItemId,
        WishlistItem = comment.WishlistItem?.ToModel(),
        UserId = comment.UserId,
        User = comment.User.ToModel()
    }.WithEntityFields(comment);

    public static ItemReservationModel ToModel(this ItemReservation reservation) => new ItemReservationModel
    {
        WishlistItemId = reservation.WishlistItemId,
        WishlistItem = reservation.WishlistItem?.ToModel(),
        UserId = reservation.UserId ?? string.Empty,
        User = reservation.User.ToModel(),
        ReservationDate = reservation.ReservationDate,
        IsAnonymous = reservation.IsAnonymous
    }.WithEntityFields(reservation);
}