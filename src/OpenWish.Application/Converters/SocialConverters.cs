using OpenWish.Application.Models;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;

namespace OpenWish.Application.Converters;

internal static class SocialConverters
{
    public static FriendRequestModel ToModel(this FriendRequest request) => new FriendRequestModel
    {
        RequesterId = request.RequesterId,
        Requester = request.Requester.ToModel(),
        ReceiverId = request.ReceiverId,
        Receiver = request.Receiver.ToModel(),
        RequestDate = request.RequestDate,
        Status = request.Status
    }.WithEntityFields(request);

    public static PendingFriendInviteModel ToModel(this PendingFriendInvite invite) => new PendingFriendInviteModel
    {
        SenderUserId = invite.SenderUserId,
        Sender = invite.Sender.ToModel(),
        Email = invite.Email,
        InviteDate = invite.InviteDate,
        Status = invite.Status
    }.WithEntityFields(invite);

    public static ActivityLogModel ToModel(this ActivityLog activity) => new ActivityLogModel
    {
        UserId = activity.UserId,
        User = activity.User.ToModel(),
        ActivityType = activity.ActivityType,
        Description = activity.Description,
        WishlistId = activity.WishlistId,
        Wishlist = activity.Wishlist?.ToModel(),
        WishlistItemId = activity.WishlistItemId,
        WishlistItem = activity.WishlistItem?.ToModel()
    }.WithEntityFields(activity);

    public static NotificationModel ToModel(this Notification notification) => new NotificationModel
    {
        Message = notification.Message,
        Title = notification.Title,
        Type = notification.Type,
        SenderUserId = notification.SenderUserId,
        Date = notification.Date,
        IsRead = notification.IsRead,
        UserId = notification.UserId,
        User = notification.User.ToModel(),
        SenderUser = notification.SenderUser.ToModel(),
        Action = NotificationActionMapper.Deserialize(notification.ActionData)
    }.WithEntityFields(notification);
}