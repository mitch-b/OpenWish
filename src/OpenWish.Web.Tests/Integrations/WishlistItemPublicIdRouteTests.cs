using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed class WishlistItemPublicIdRouteTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task ItemRoutes_AddressItemsByPublicIdBecauseInternalIdsAreNotSerialized()
    {
        using var owner = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var list = await owner.CreateWishlistAsync($"Public id routes {Guid.NewGuid():N}");
        var otherList = await owner.CreateWishlistAsync($"Other list {Guid.NewGuid():N}");
        await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Route idea" });
        var item = Assert.Single(await owner.GetItemsAsync(list.PublicId));
        Assert.Equal(0, item.Id);
        var path = $"api/wishlists/{list.PublicId}/items/by-public-id/{item.PublicId}";

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.GetAsync($"{path}/reservation")).StatusCode);

        var commentResponse = await owner.Client.PostAsJsonAsync($"{path}/comments", new { Text = "Looks great" });
        commentResponse.EnsureSuccessStatusCode();
        var comments = await owner.Client.GetFromJsonAsync<List<ItemCommentModel>>($"{path}/comments", OpenWishBrowser.Json);
        var comment = Assert.Single(comments!);
        var removed = await owner.Client.DeleteAsync($"api/wishlists/comments/by-public-id/{comment.PublicId}");
        removed.EnsureSuccessStatusCode();
        Assert.True(await removed.Content.ReadFromJsonAsync<bool>());

        using var stranger = factory.CreateBrowser();
        await stranger.SignInAsync("friend");
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.Client.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync(
            $"api/wishlists/{otherList.PublicId}/items/by-public-id/{item.PublicId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(path)).StatusCode);
        Assert.Empty(await owner.GetItemsAsync(list.PublicId));
    }

    [Fact]
    public async Task ItemRoutes_ApplyItemPrivacyWithEitherIdentifier()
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
        var editorId = await context.Users.Where(user => user.Email == "playwright-friend@openwish.local")
            .Select(user => user.Id).SingleAsync();
        var itemIds = await context.WishlistItems.Where(item => item.Wishlist!.PublicId == list.PublicId)
            .ToDictionaryAsync(item => item.PublicId, item => item.Id);
        var listId = await context.Wishlists.Where(wishlist => wishlist.PublicId == list.PublicId)
            .Select(wishlist => wishlist.Id).SingleAsync();
        context.WishlistPermissions.Add(new WishlistPermission { WishlistId = listId, UserId = editorId, PermissionType = "Edit" });
        await context.SaveChangesAsync();

        var itemsPath = $"api/wishlists/{list.PublicId}/items";
        foreach (var (client, item) in new[] { (editor.Client, privateItem), (owner.Client, surprise) })
        {
            foreach (var path in new[] { $"{itemsPath}/{itemIds[item.PublicId]}", $"{itemsPath}/by-public-id/{item.PublicId}" })
            {
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{path}/comments")).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"{path}/comments", new { Text = "A comment" })).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{path}/reservation")).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"{path}/reserve", new { IsAnonymous = false })).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(path, new WishlistItemModel
                {
                    PublicId = item.PublicId,
                    Name = "Changed"
                })).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(path)).StatusCode);
            }
        }

        var visiblePath = $"{itemsPath}/{itemIds[visible.PublicId]}";
        (await editor.Client.PostAsJsonAsync($"{visiblePath}/comments", new { Text = "Looks great" })).EnsureSuccessStatusCode();
        var comments = await editor.Client.GetFromJsonAsync<List<ItemCommentModel>>($"{visiblePath}/comments");
        Assert.Equal("Looks great", Assert.Single(comments!).Text);
        var reserved = await editor.Client.PostAsJsonAsync($"{visiblePath}/reserve", new { IsAnonymous = false });
        reserved.EnsureSuccessStatusCode();
        Assert.True(await reserved.Content.ReadFromJsonAsync<bool>());
        Assert.Equal(HttpStatusCode.OK, (await editor.Client.GetAsync($"{visiblePath}/reservation")).StatusCode);
        (await editor.Client.PutAsJsonAsync(visiblePath, new WishlistItemModel { Name = "Edited" })).EnsureSuccessStatusCode();
        Assert.Equal("Edited", (await editor.Client.GetFromJsonAsync<WishlistItemModel>(visiblePath))?.Name);
        Assert.Equal(HttpStatusCode.NoContent, (await editor.Client.DeleteAsync(visiblePath)).StatusCode);

        Assert.Equal("Private", Assert.Single(await owner.GetItemsAsync(list.PublicId)).Name);
        Assert.Equal("Surprise", Assert.Single(await editor.GetItemsAsync(list.PublicId)).Name);

        var activities = await owner.Client.GetFromJsonAsync<List<ActivityLogModel>>("api/activities/user?count=100");
        var listActivities = activities!.Where(activity => activity.Wishlist?.PublicId == list.PublicId).ToList();
        Assert.Contains(listActivities, activity => activity.WishlistItem?.PublicId == privateItem.PublicId);
        Assert.DoesNotContain(listActivities, activity => activity.Description.Contains("Surprise", StringComparison.Ordinal));
        Assert.DoesNotContain(listActivities, activity =>
            activity.WishlistItem?.PublicId == surprise.PublicId ||
            activity.Wishlist!.Items.Any(item => item.PublicId == surprise.PublicId));
    }
}