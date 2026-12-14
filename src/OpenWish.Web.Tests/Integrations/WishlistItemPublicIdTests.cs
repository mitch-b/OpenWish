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

        Assert.Null(await owner.UseAsync<IWishlistService, ItemReservationModel?>((wishlists, userId) =>
            wishlists.GetItemReservationByPublicIdAsync(list.PublicId, item.PublicId, userId)));

        await owner.UseAsync<IWishlistService>((wishlists, userId) =>
            wishlists.AddCommentToItemByPublicIdAsync(list.PublicId, item.PublicId, userId, "Looks great"));
        var comment = Assert.Single(await owner.UseAsync<IWishlistService, IEnumerable<ItemCommentModel>>((wishlists, userId) =>
            wishlists.GetItemCommentsByPublicIdAsync(list.PublicId, item.PublicId, userId)));
        Assert.True(await owner.UseAsync<IWishlistService, bool>((wishlists, userId) =>
            wishlists.RemoveItemCommentByPublicIdAsync(comment.PublicId, userId)));

        using var stranger = factory.CreateBrowser();
        await stranger.SignInAsync("friend");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stranger.UseAsync<IWishlistService, bool>((wishlists, userId) =>
            wishlists.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, item.PublicId, userId)));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => owner.UseAsync<IWishlistService, bool>((wishlists, userId) =>
            wishlists.RemoveItemFromWishlistByPublicIdAsync(otherList.PublicId, item.PublicId, userId)));

        Assert.True(await owner.UseAsync<IWishlistService, bool>((wishlists, userId) =>
            wishlists.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, item.PublicId, userId)));
        Assert.Empty(await owner.GetItemsAsync(list.PublicId));
    }

    [Fact]
    public async Task ItemActions_ApplyItemPrivacyWithEitherIdentifier()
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
        var itemIds = await context.WishlistItems.Where(item => item.Wishlist!.PublicId == list.PublicId)
            .ToDictionaryAsync(item => item.PublicId, item => item.Id);
        var listId = await context.Wishlists.Where(wishlist => wishlist.PublicId == list.PublicId)
            .Select(wishlist => wishlist.Id).SingleAsync();
        context.WishlistPermissions.Add(new WishlistPermission { WishlistId = listId, UserId = editor.UserId, PermissionType = "Edit" });
        await context.SaveChangesAsync();

        var changed = new WishlistItemModel { Name = "Changed" };
        foreach (var (browser, item) in new[] { (editor, privateItem), (owner, surprise) })
        {
            var id = itemIds[item.PublicId];
            var hiddenActions = new Func<IWishlistService, string, Task>[]
            {
                (wishlists, userId) => wishlists.GetItemCommentsByPublicIdAsync(list.PublicId, id, userId),
                (wishlists, userId) => wishlists.GetItemCommentsByPublicIdAsync(list.PublicId, item.PublicId, userId),
                (wishlists, userId) => wishlists.AddCommentToItemByPublicIdAsync(list.PublicId, id, userId, "A comment"),
                (wishlists, userId) => wishlists.AddCommentToItemByPublicIdAsync(list.PublicId, item.PublicId, userId, "A comment"),
                (wishlists, userId) => wishlists.GetItemReservationByPublicIdAsync(list.PublicId, id, userId),
                (wishlists, userId) => wishlists.GetItemReservationByPublicIdAsync(list.PublicId, item.PublicId, userId),
                (wishlists, userId) => wishlists.ReserveItemByPublicIdAsync(list.PublicId, id, userId),
                (wishlists, userId) => wishlists.ReserveItemByPublicIdAsync(list.PublicId, item.PublicId, userId),
                (wishlists, userId) => wishlists.UpdateWishlistItemByPublicIdAsync(list.PublicId, id, changed, userId),
                (wishlists, userId) => wishlists.UpdateWishlistItemByPublicIdAsync(list.PublicId, item.PublicId, changed, userId),
                (wishlists, userId) => wishlists.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, id, userId),
                (wishlists, userId) => wishlists.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, item.PublicId, userId)
            };
            foreach (var action in hiddenActions)
            {
                await Assert.ThrowsAsync<KeyNotFoundException>(() => browser.UseAsync(action));
            }
        }

        var visibleId = itemIds[visible.PublicId];
        await editor.UseAsync<IWishlistService>((wishlists, userId) =>
            wishlists.AddCommentToItemByPublicIdAsync(list.PublicId, visibleId, userId, "Looks great"));
        var comments = await editor.UseAsync<IWishlistService, IEnumerable<ItemCommentModel>>((wishlists, userId) =>
            wishlists.GetItemCommentsByPublicIdAsync(list.PublicId, visibleId, userId));
        Assert.Equal("Looks great", Assert.Single(comments).Text);
        Assert.True(await editor.UseAsync<IWishlistService, bool>((wishlists, userId) =>
            wishlists.ReserveItemByPublicIdAsync(list.PublicId, visibleId, userId)));
        Assert.NotNull(await editor.UseAsync<IWishlistService, ItemReservationModel?>((wishlists, userId) =>
            wishlists.GetItemReservationByPublicIdAsync(list.PublicId, visibleId, userId)));
        await editor.UseAsync<IWishlistService>((wishlists, userId) =>
            wishlists.UpdateWishlistItemByPublicIdAsync(list.PublicId, visibleId, new WishlistItemModel { Name = "Edited" }, userId));
        Assert.Equal("Edited", (await editor.UseAsync<IWishlistService, WishlistItemModel>((wishlists, userId) =>
            wishlists.GetWishlistItemByPublicIdAsync(list.PublicId, visibleId, userId))).Name);
        Assert.True(await editor.UseAsync<IWishlistService, bool>((wishlists, userId) =>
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