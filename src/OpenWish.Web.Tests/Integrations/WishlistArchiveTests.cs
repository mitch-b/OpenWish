using OpenWish.Shared.Models;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed class WishlistArchiveTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task Archive_IsOwnerOnly_AndRestoresContributorAccess()
    {
        using var owner = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        using var contributor = factory.CreateBrowser();
        await contributor.SignInAsync("friend");
        var list = await owner.CreateWishlistAsync($"Archived list {Guid.NewGuid():N}");
        await owner.UseAsync<IWishlistSharingService>((wishlists, userId) =>
            wishlists.ShareWishlistByPublicIdAsync(list.PublicId, contributor.UserId, "Edit", userId));
        await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Holiday gift" });
        Task view() => contributor.UseAsync<IWishlistService>((wishlists, userId) => wishlists.GetWishlistByPublicIdAsync(list.PublicId, userId));
        Task setArchived(OpenWishBrowser browser, bool archived) => browser.UseAsync<IWishlistService>((wishlists, userId) =>
            wishlists.SetWishlistArchivedAsync(list.PublicId, userId, archived));
        Task addItem(string name) => contributor.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = name });

        await view();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => setArchived(contributor, true));
        await setArchived(owner, true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(view);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => addItem("Inaccessible draft"));

        var active = await owner.GetWishlistsAsync();
        var archived = await owner.UseAsync<IWishlistService, IEnumerable<WishlistModel>>((wishlists, userId) =>
            wishlists.GetUserWishlistsAsync(userId, archived: true));
        Assert.DoesNotContain(active, wishlist => wishlist.PublicId == list.PublicId);
        var archivedList = Assert.Single(archived, wishlist => wishlist.PublicId == list.PublicId);
        Assert.True(archivedList.IsArchived);
        Assert.Equal("Holiday gift", Assert.Single(archivedList.Items).Name);

        await setArchived(owner, false);
        await view();
        await addItem("After restore");
    }
}