using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Data;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed class PublicWishlistAccessTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task PublicLinksOnlyExposeShareableIdeasAndFollowTheListLifecycle()
    {
        using var owner = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        using var guest = factory.CreateBrowser();
        using var friend = factory.CreateBrowser();
        await friend.SignInAsync("friend");

        var list = await owner.CreateWishlistAsync("Public link lifecycle");
        await Assert.ThrowsAsync<KeyNotFoundException>(() => PublicLinkAsync(owner, list));
        await PublishAsync(owner, list, reserve: false, buy: true);
        var link = await PublicLinkAsync(owner, list);
        var settings = await GetWishlistAsync(owner, list);
        Assert.True(settings.IsPublicByLink);
        Assert.False(settings.IsPrivate);
        Assert.False(settings.IsFriendsOnly);
        Assert.False(settings.AllowGuestPurchases);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PublicLinkAsync(friend, list));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PublicLinkAsync(friend, list, replace: true));
        Assert.DoesNotContain(link, JsonSerializer.Serialize(await GetWishlistAsync(owner, list), OpenWishBrowser.Json));

        await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Visible gift", Price = 1450m, PriceCurrency = "UAH" });
        await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Private gift", IsPrivate = true });
        var archived = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Archived gift" });
        var received = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Received gift" });
        var hidden = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Hidden gift" });
        var deleted = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Deleted gift" });
        await owner.UseAsync<IWishlistItemService>((wishlists, userId) =>
            wishlists.SetWishlistItemArchivedByPublicIdAsync(list.PublicId, archived.PublicId, true, userId));
        await owner.UseAsync<IWishlistItemService>((wishlists, userId) => wishlists.SetWishlistItemReceivedByPublicIdAsync(
            list.PublicId, received.PublicId, new SetWishlistItemReceivedRequest { IsReceived = true }, userId));
        Assert.True(await owner.UseAsync<IWishlistItemService, bool>((wishlists, userId) =>
            wishlists.RemoveItemFromWishlistByPublicIdAsync(list.PublicId, deleted.PublicId, userId)));
        var contextFactory = factory.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using (var context = await contextFactory.CreateDbContextAsync())
        {
            await context.WishlistItems.Where(i => i.PublicId == hidden.PublicId)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.IsHiddenFromOwner, true));
        }

        var landing = await guest.Client.GetAsync(link);
        var html = await ReadPageAsync(landing);
        Assert.Contains("Visible gift", html);
        Assert.Contains("1,450.00 UAH", html);
        foreach (var name in new[] { "Private gift", "Archived gift", "Received gift", "Hidden gift", "Deleted gift" })
        {
            Assert.DoesNotContain(name, html);
        }

        Assert.True(landing.Headers.CacheControl?.NoStore);
        Assert.Equal("noindex, nofollow", Assert.Single(landing.Headers.GetValues("X-Robots-Tag")));
        Assert.Equal("no-referrer", Assert.Single(landing.Headers.GetValues("Referrer-Policy")));
        var readOnly = await PostShoppingAsync(guest, link, html, "show");
        Assert.Contains("New guest reservations are turned off", readOnly);
        Assert.DoesNotContain("Reserve:", readOnly);

        var newLink = await PublicLinkAsync(owner, list, replace: true);
        Assert.NotEqual(link, newLink);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.GetAsync(link)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.Client.GetAsync(newLink)).StatusCode);

        await SetArchivedAsync(owner, list, true);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.GetAsync(newLink)).StatusCode);
        await SetArchivedAsync(owner, list, false);
        Assert.Equal(HttpStatusCode.OK, (await guest.Client.GetAsync(newLink)).StatusCode);

        await UpdateAsync(owner, list, new WishlistModel { Name = list.Name, IsPrivate = true });
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.GetAsync(newLink)).StatusCode);
        await PublishAsync(owner, list, reserve: false, buy: false);
        var republished = await PublicLinkAsync(owner, list);
        Assert.NotEqual(newLink, republished);
        await owner.UseAsync<IWishlistService>((wishlists, userId) => wishlists.DeleteWishlistByPublicIdAsync(list.PublicId, userId));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.GetAsync(republished)).StatusCode);
    }

    [Fact]
    public async Task GuestClaimsStayBehindTheShoppingChoiceAndOnlyTheirBrowserCanChangeThem()
    {
        using var owner = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        using var shopper = factory.CreateBrowser();
        using var other = factory.CreateBrowser();

        var list = await owner.CreateWishlistAsync("Guest gift privacy");
        await PublishAsync(owner, list, reserve: true, buy: true);
        var item = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "A surprise gift" });
        var link = await PublicLinkAsync(owner, list);
        var preview = await ReadPageAsync(await shopper.Client.GetAsync(link));
        Assert.Contains("Show shopping status", preview);
        Assert.DoesNotContain("data-shopping-status=", preview);
        Assert.Equal(HttpStatusCode.BadRequest, (await shopper.Client.PostAsync(link, new FormUrlEncodedContent(
            new Dictionary<string, string> { ["_handler"] = "shared-wishlist", ["Input.Command"] = "show" }))).StatusCode);

        var shop = await PostShoppingAsync(shopper, link, preview, "show");
        Assert.Contains($"Reserve:{item.PublicId}", shop);
        Assert.True(shop.IndexOf("class=\"shared-default-submit\" disabled", StringComparison.Ordinal) <
            shop.IndexOf($"Reserve:{item.PublicId}", StringComparison.Ordinal),
            "A disabled default button must come first so Enter in the name field cannot reserve a gift.");
        var spoofed = await PostShoppingAsync(shopper, link, shop, $"Reserve:{item.PublicId}", "Nova\u202Etseug");
        Assert.Contains("Enter a first name or nickname", spoofed);
        Assert.DoesNotContain("data-shopping-status=", spoofed);
        var claimed = await PostShoppingAsync(shopper, link, spoofed, $"Reserve:{item.PublicId}", "  Nova Guest  ");
        Assert.Contains("data-shopping-status=\"reserved\"", claimed);
        Assert.Contains("By you", claimed);
        Assert.Contains("Gift reserved for you.", claimed);
        var bought = await PostShoppingAsync(shopper, link, claimed, $"Buy:{item.PublicId}");
        Assert.Contains("data-shopping-status=\"bought\"", bought);
        var otherPreview = await ReadPageAsync(await other.Client.GetAsync(link));
        Assert.DoesNotContain("Nova Guest", otherPreview);
        Assert.DoesNotContain("data-shopping-status=", otherPreview);
        var otherShop = await PostShoppingAsync(other, link, otherPreview, "show");
        Assert.Contains("data-shopping-status=\"bought\"", otherShop);
        Assert.Contains("Nova Guest", otherShop);
        Assert.DoesNotContain("UndoBuy:", otherShop);
        var rejected = await PostShoppingAsync(other, link, otherShop, $"UndoBuy:{item.PublicId}");
        Assert.Contains("Only the browser that reserved", rejected);
        Assert.Contains("data-shopping-status=\"bought\"", rejected);

        var ownerPreview = await ReadPageAsync(await owner.Client.GetAsync(link + "?shopping=true"));
        Assert.DoesNotContain("Show shopping status", ownerPreview);
        Assert.DoesNotContain("Nova Guest", ownerPreview);
        Assert.DoesNotContain("data-shopping-status=", ownerPreview);
        var ownItem = Assert.Single(await owner.GetItemsAsync(list.PublicId));
        Assert.Empty(ownItem.Reservations);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => owner.UseAsync<IWishlistItemReservationService, bool>((wishlists, userId) =>
            wishlists.ReserveItemByPublicIdAsync(list.PublicId, item.PublicId, userId)));
        Assert.Null(await owner.UseAsync<IWishlistItemReservationService, ItemReservationModel?>((wishlists, userId) =>
            wishlists.GetItemReservationByPublicIdAsync(list.PublicId, item.PublicId, userId)));

        await PublishAsync(owner, list, reserve: false, buy: false);
        var returning = await ReadPageAsync(await shopper.Client.GetAsync(link));
        Assert.DoesNotContain("data-shopping-status=", returning);
        var reopened = await PostShoppingAsync(shopper, link, returning, "show");
        Assert.Contains("By you", reopened);
        var undone = await PostShoppingAsync(shopper, link, reopened, $"UndoBuy:{item.PublicId}");
        Assert.Contains("data-shopping-status=\"reserved\"", undone);
        Assert.DoesNotContain($"Buy:{item.PublicId}", undone);
        var confirming = await PostShoppingAsync(shopper, link, undone, $"ConfirmCancel:{item.PublicId}");
        Assert.Contains("role=\"alertdialog\"", confirming);
        Assert.Contains("data-shopping-status=\"reserved\"", confirming);
        var cancelled = await PostShoppingAsync(shopper, link, confirming, $"Cancel:{item.PublicId}");
        Assert.Contains("Reservation released.", cancelled);
        Assert.DoesNotContain("data-shopping-status=", cancelled);
        Assert.DoesNotContain("Reserve:", cancelled);
    }

    [Fact]
    public async Task GuestAndAccountReservationsHaveExactlyOneWinner()
    {
        using var owner = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        using var friend = factory.CreateBrowser();
        await friend.SignInAsync("friend");
        using var guest = factory.CreateBrowser();

        var list = await owner.CreateWishlistAsync("Competing gift claims");
        await PublishAsync(owner, list, reserve: true, buy: false);
        await owner.UseAsync<IWishlistSharingService>((wishlists, userId) =>
            wishlists.ShareWishlistByPublicIdAsync(list.PublicId, friend.UserId, "View", userId));
        var item = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "One gift" });
        var link = await PublicLinkAsync(owner, list);
        var preview = await ReadPageAsync(await guest.Client.GetAsync(link));
        var shop = await PostShoppingAsync(guest, link, preview, "show");
        var guestAttempt = PostShoppingAsync(guest, link, shop, $"Reserve:{item.PublicId}");
        var accountAttempt = friend.UseAsync<IWishlistItemReservationService, bool>((wishlists, userId) =>
            wishlists.ReserveItemByPublicIdAsync(list.PublicId, item.PublicId, userId));

        await Task.WhenAll(guestAttempt, accountAttempt);
        var accountWon = await accountAttempt;
        Assert.Equal(!accountWon, (await guestAttempt).Contains("By you", StringComparison.Ordinal));
        var contextFactory = factory.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var context = await contextFactory.CreateDbContextAsync();
        var claims = await context.ItemReservations
            .Where(r => !r.Deleted && r.WishlistItem!.PublicId == item.PublicId)
            .ToListAsync();
        Assert.Equal(accountWon, Assert.Single(claims).UserId is not null);
        Assert.DoesNotContain($"Buy:{item.PublicId}", await guestAttempt);
    }

    private static async Task<string> PublicLinkAsync(OpenWishBrowser browser, WishlistModel list, bool replace = false) =>
        (await browser.UseAsync<IWishlistService, WishlistPublicLink>((wishlists, userId) =>
            wishlists.GetPublicLinkAsync(list.PublicId, userId, replace))).Path;

    private static Task<WishlistModel> GetWishlistAsync(OpenWishBrowser browser, WishlistModel list) =>
        browser.UseAsync<IWishlistService, WishlistModel>((wishlists, userId) => wishlists.GetWishlistByPublicIdAsync(list.PublicId, userId));

    private static Task SetArchivedAsync(OpenWishBrowser owner, WishlistModel list, bool archived) =>
        owner.UseAsync<IWishlistService>((wishlists, userId) => wishlists.SetWishlistArchivedAsync(list.PublicId, userId, archived));

    private static Task UpdateAsync(OpenWishBrowser owner, WishlistModel list, WishlistModel changes) =>
        owner.UseAsync<IWishlistService>((wishlists, userId) => wishlists.UpdateWishlistByPublicIdAsync(list.PublicId, changes, userId));

    private static Task PublishAsync(OpenWishBrowser owner, WishlistModel list, bool reserve, bool buy) =>
        UpdateAsync(owner, list, new WishlistModel
        {
            Name = list.Name,
            IsPublicByLink = true,
            AllowGuestReservations = reserve,
            AllowGuestPurchases = buy
        });

    private static async Task<string> ReadPageAsync(HttpResponseMessage response)
    {
        var html = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"Unexpected response {(int)response.StatusCode}: {html}");
        return html;
    }

    private static async Task<string> PostShoppingAsync(
        OpenWishBrowser browser, string link, string html, string command, string? name = null)
    {
        var fields = OpenWishBrowser.FormFields(html, "shared-wishlist");
        fields.Add(new("Input.Command", command));
        if (name is not null)
        {
            fields.Add(new("Input.GuestName", name));
        }

        return await ReadPageAsync(await browser.Client.PostAsync(link, new FormUrlEncodedContent(fields)));
    }
}