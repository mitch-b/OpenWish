using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed class WishlistItemPublicIdTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task ItemActions_AddressItemsByPublicId()
    {
        using var owner = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var list = await owner.CreateWishlistAsync($"Public id items {Guid.NewGuid():N}");
        var otherList = await owner.CreateWishlistAsync($"Other list {Guid.NewGuid():N}");
        await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Route idea" });
        var item = Assert.Single(await owner.GetItemsAsync(list.PublicId));

        Assert.Null(await owner.UseAsync<IWishlistItemReservationService, ItemReservationModel?>((wishlists, userId) =>
            wishlists.GetItemReservationByPublicIdAsync(list.PublicId, item.PublicId, userId)));

        await owner.UseAsync<IWishlistItemCommentService>((wishlists, userId) =>
            wishlists.AddCommentToItemByPublicIdAsync(list.PublicId, item.PublicId, userId, "Looks great"));
        var comment = Assert.Single(await owner.UseAsync<IWishlistItemCommentService, IEnumerable<ItemCommentModel>>((wishlists, userId) =>
            wishlists.GetItemCommentsByPublicIdAsync(list.PublicId, item.PublicId, userId)));
        Assert.True(await owner.UseAsync<IWishlistItemCommentService, bool>((wishlists, userId) =>
            wishlists.RemoveItemCommentByPublicIdAsync(comment.PublicId, userId)));

        using var stranger = factory.CreateBrowser();
        await stranger.SignInAsync("friend");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stranger.UseAsync<IWishlistItemService, bool>((wishlists, userId) =>
            wishlists.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, item.PublicId, userId)));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => owner.UseAsync<IWishlistItemService, bool>((wishlists, userId) =>
            wishlists.RemoveItemFromWishlistByPublicIdAsync(otherList.PublicId, item.PublicId, userId)));

        Assert.True(await owner.UseAsync<IWishlistItemService, bool>((wishlists, userId) =>
            wishlists.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, item.PublicId, userId)));
        Assert.Empty(await owner.GetItemsAsync(list.PublicId));
    }

    [Fact]
    public async Task ItemActions_ApplyItemPrivacy()
    {
        using var owner = factory.CreateBrowser();
        using var editor = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        await editor.SignInAsync("friend");
        var list = await owner.CreateWishlistAsync("Item permissions");
        var privateItem = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Private", IsPrivate = true });
        var surprise = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Surprise", IsHiddenFromOwner = true });
        var visible = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Visible" });

        using var scope = factory.Services.CreateScope();
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>()
            .CreateDbContextAsync();
        var listId = await context.Wishlists.Where(wishlist => wishlist.PublicId == list.PublicId)
            .Select(wishlist => wishlist.Id).SingleAsync();
        context.WishlistPermissions.Add(new WishlistPermission { WishlistId = listId, UserId = editor.UserId, PermissionType = "Edit" });
        await context.SaveChangesAsync();

        var changed = new WishlistItemModel { Name = "Changed" };
        foreach (var (browser, item) in new[] { (editor, privateItem), (owner, surprise) })
        {
            var hiddenActions = new Func<Task>[]
            {
                () => browser.UseAsync<IWishlistItemCommentService>((comments, userId) =>
                    comments.GetItemCommentsByPublicIdAsync(list.PublicId, item.PublicId, userId)),
                () => browser.UseAsync<IWishlistItemCommentService>((comments, userId) =>
                    comments.AddCommentToItemByPublicIdAsync(list.PublicId, item.PublicId, userId, "A comment")),
                () => browser.UseAsync<IWishlistItemReservationService>((reservations, userId) =>
                    reservations.GetItemReservationByPublicIdAsync(list.PublicId, item.PublicId, userId)),
                () => browser.UseAsync<IWishlistItemReservationService>((reservations, userId) =>
                    reservations.ReserveItemByPublicIdAsync(list.PublicId, item.PublicId, userId)),
                () => browser.UseAsync<IWishlistItemService>((items, userId) =>
                    items.UpdateWishlistItemByPublicIdAsync(list.PublicId, item.PublicId, changed, userId)),
                () => browser.UseAsync<IWishlistItemService>((items, userId) =>
                    items.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, item.PublicId, userId))
            };
            foreach (var action in hiddenActions)
            {
                await Assert.ThrowsAsync<KeyNotFoundException>(action);
            }
        }

        var visibleId = visible.PublicId;
        await editor.UseAsync<IWishlistItemCommentService>((wishlists, userId) =>
            wishlists.AddCommentToItemByPublicIdAsync(list.PublicId, visibleId, userId, "Looks great"));
        var comments = await editor.UseAsync<IWishlistItemCommentService, IEnumerable<ItemCommentModel>>((wishlists, userId) =>
            wishlists.GetItemCommentsByPublicIdAsync(list.PublicId, visibleId, userId));
        Assert.Equal("Looks great", Assert.Single(comments).Text);
        Assert.True(await editor.UseAsync<IWishlistItemReservationService, bool>((wishlists, userId) =>
            wishlists.ReserveItemByPublicIdAsync(list.PublicId, visibleId, userId)));
        Assert.NotNull(await editor.UseAsync<IWishlistItemReservationService, ItemReservationModel?>((wishlists, userId) =>
            wishlists.GetItemReservationByPublicIdAsync(list.PublicId, visibleId, userId)));
        await editor.UseAsync<IWishlistItemService>((wishlists, userId) =>
            wishlists.UpdateWishlistItemByPublicIdAsync(list.PublicId, visibleId, new WishlistItemModel { Name = "Edited" }, userId));
        Assert.Equal("Edited", (await editor.GetItemsAsync(list.PublicId)).Single(i => i.PublicId == visibleId).Name);
        Assert.True(await editor.UseAsync<IWishlistItemService, bool>((wishlists, userId) =>
            wishlists.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, visibleId, userId)));

        Assert.Equal("Private", Assert.Single(await owner.GetItemsAsync(list.PublicId)).Name);
        Assert.Equal("Surprise", Assert.Single(await editor.GetItemsAsync(list.PublicId)).Name);

        var activities = await owner.UseAsync<IActivityService, IEnumerable<ActivityLogModel>>((feed, userId) =>
            feed.GetUserActivityFeedAsync(userId, 100));
        var listActivities = activities.Where(activity => activity.Wishlist?.PublicId == list.PublicId).ToList();
        Assert.Contains(listActivities, activity => activity.WishlistItem?.PublicId == privateItem.PublicId);
        Assert.DoesNotContain(listActivities, activity => activity.Description.Contains("Surprise", StringComparison.Ordinal));
        Assert.DoesNotContain(listActivities, activity =>
            activity.WishlistItem?.PublicId == surprise.PublicId ||
            activity.Wishlist!.Items.Any(item => item.PublicId == surprise.PublicId));
    }
}