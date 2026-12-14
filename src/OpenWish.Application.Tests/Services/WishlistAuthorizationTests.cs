using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWish.Application.Services;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Application.Tests.Services;

public class WishlistAuthorizationTests
{
    [Theory]
    [InlineData("View", false)]
    [InlineData("Edit", true)]
    [InlineData("Admin", true)]
    public async Task CanUserEditWishlistAsync_EnforcesPermissionLevel(string permissionType, bool expected)
    {
        var factory = CreateFactory();
        await using (var context = factory.CreateDbContext())
        {
            var wishlist = CreateWishlist();
            context.Wishlists.Add(wishlist);
            context.WishlistPermissions.Add(new WishlistPermission
            {
                Wishlist = wishlist,
                UserId = "collaborator",
                PermissionType = permissionType
            });
            await context.SaveChangesAsync();
        }

        var service = new WishlistService(
            factory,
            new NoOpActivityService(),
            NullLogger<WishlistService>.Instance);

        var canEdit = await service.CanUserEditWishlistAsync(1, "collaborator");

        Assert.Equal(expected, canEdit);
    }

    [Fact]
    public async Task UpdateWishlistByPublicIdAsync_RejectsNonOwner()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = new WishlistService(
            factory,
            new NoOpActivityService(),
            NullLogger<WishlistService>.Instance);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.UpdateWishlistByPublicIdAsync(
                wishlist.PublicId,
                new WishlistModel { Name = "Exposed", IsPrivate = false },
                "collaborator"));

        await using var verificationContext = factory.CreateDbContext();
        var unchanged = await verificationContext.Wishlists.SingleAsync();
        Assert.Equal("Private wishlist", unchanged.Name);
        Assert.True(unchanged.IsPrivate);
    }

    [Fact]
    public async Task OwnerOnlyPublicIdOperations_RejectUsersWhoCanOnlyView()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var item = new WishlistItem { Name = "Tea infuser", Wishlist = wishlist };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(item);
            context.WishlistPermissions.Add(new WishlistPermission { Wishlist = wishlist, UserId = "viewer", PermissionType = "View" });
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var id = wishlist.PublicId;
        Func<Task>[] operations =
        [
            () => service.DeleteWishlistByPublicIdAsync(id, "viewer"),
            () => service.UpdateWishlistItemPinByPublicIdAsync(id, item.PublicId, true, "viewer"),
            () => service.ReorderWishlistItemsByPublicIdAsync(
                id, new ReorderWishlistItemsRequest { OrderedItemPublicIds = [item.PublicId] }, "viewer"),
            () => service.ShareWishlistByPublicIdAsync(id, "viewer", "Admin", "viewer"),
            () => service.CreateSharingLinkByPublicIdAsync(id, "View", "viewer"),
            () => service.GetWishlistPermissionsByPublicIdAsync(id, "viewer"),
            () => service.RemoveWishlistPermissionByPublicIdAsync(id, "viewer", "viewer"),
            () => service.GetFriendsWithAccessByPublicIdAsync(id, "viewer"),
            () => service.AddItemToWishlistByPublicIdAsync(id, new WishlistItemModel { Name = "Sneaky" }, "viewer"),
        ];
        foreach (var operation in operations)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(operation);
        }

        await using var verificationContext = factory.CreateDbContext();
        var stored = await verificationContext.Wishlists.Include(w => w.Items).SingleAsync();
        Assert.False(stored.Deleted);
        Assert.Equal(["Tea infuser"], stored.Items.Select(i => i.Name));
        Assert.False(stored.Items.Single().IsPinned);
        Assert.Equal("View", (await verificationContext.WishlistPermissions.SingleAsync()).PermissionType);
        Assert.Empty(verificationContext.WishlistPermissions.Where(p => p.Deleted));
    }

    [Fact]
    public async Task OwnerOnlyPublicIdOperations_AllowTheOwner()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            context.Users.Add(new ApplicationUser { Id = "friend", UserName = "friend" });
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        await service.ShareWishlistByPublicIdAsync(wishlist.PublicId, "friend", "View", "owner");
        Assert.Single(await service.GetWishlistPermissionsByPublicIdAsync(wishlist.PublicId, "owner"));
        Assert.True(await service.RemoveWishlistPermissionByPublicIdAsync(wishlist.PublicId, "friend", "owner"));
        await service.DeleteWishlistByPublicIdAsync(wishlist.PublicId, "owner");

        await using var verificationContext = factory.CreateDbContext();
        Assert.True((await verificationContext.Wishlists.SingleAsync()).Deleted);
    }

    [Fact]
    public async Task AddItemToWishlistByPublicIdAsync_AllowsUsersWithEditPermission()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistPermissions.Add(new WishlistPermission { Wishlist = wishlist, UserId = "editor", PermissionType = "Edit" });
            await context.SaveChangesAsync();
        }

        var added = await CreateService(factory).AddItemToWishlistByPublicIdAsync(
            wishlist.PublicId, new WishlistItemModel { Name = "Tea infuser" }, "editor");

        Assert.Equal("Tea infuser", added.Name);
    }

    [Fact]
    public async Task GetWishlistItemsByPublicIdAsync_RejectsUsersWithoutAccess()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var item = new WishlistItem { Name = "Tea infuser", Wishlist = wishlist };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(item);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.GetWishlistItemsByPublicIdAsync(wishlist.PublicId, "stranger"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.GetWishlistItemByPublicIdAsync(wishlist.PublicId, item.Id, "stranger"));
    }

    [Fact]
    public async Task CreateWishlistAsync_IgnoresInlinePermissions()
    {
        var factory = CreateFactory();
        var service = CreateService(factory);

        var wishlist = await service.CreateWishlistAsync(new WishlistModel
        {
            Name = "Gift ideas",
            Permissions = [new WishlistPermissionModel { UserId = "friend", PermissionType = "Edit" }]
        }, "owner");

        Assert.Empty(wishlist.Permissions);
        await using var verificationContext = factory.CreateDbContext();
        Assert.Empty(await verificationContext.WishlistPermissions.ToListAsync());
    }

    [Fact]
    public async Task UpdateWishlistByPublicIdAsync_LeavesPermissionsToSharingOperations()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            context.WishlistPermissions.Add(new WishlistPermission
            {
                Wishlist = wishlist,
                UserId = "friend",
                PermissionType = "View"
            });
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var updated = await service.UpdateWishlistByPublicIdAsync(wishlist.PublicId, new WishlistModel
        {
            Name = "Updated gift ideas",
            Permissions = [new WishlistPermissionModel { UserId = "friend", PermissionType = "Admin" }]
        }, wishlist.OwnerId);

        Assert.Equal("Updated gift ideas", updated.Name);
        await using var verificationContext = factory.CreateDbContext();
        var permission = await verificationContext.WishlistPermissions.SingleAsync();
        Assert.Equal("friend", permission.UserId);
        Assert.Equal("View", permission.PermissionType);
    }

    [Fact]
    public async Task AddItemToWishlistByPublicIdAsync_ReusesMatchingRequestKey()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var item = new WishlistItemModel
        {
            PublicId = Guid.NewGuid().ToString(),
            Name = "Tea infuser",
            Description = "Fine mesh",
            IsPrivate = true
        };

        var firstResult = await service.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, item, "owner");
        var retryResult = await service.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, item, "owner");

        Assert.Equal(firstResult.Id, retryResult.Id);
        await using var verificationContext = factory.CreateDbContext();
        Assert.Single(await verificationContext.WishlistItems.ToListAsync());
    }

    [Fact]
    public async Task AddItemToWishlistByPublicIdAsync_RetryReturnsItemAfterPostCommitFailure()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var item = new WishlistItemModel
        {
            PublicId = Guid.NewGuid().ToString(),
            Name = "Tea infuser"
        };
        var failingService = new WishlistService(
            factory,
            new ThrowingActivityService(),
            NullLogger<WishlistService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failingService.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, item, "owner"));

        var retryResult = await CreateService(factory)
            .AddItemToWishlistByPublicIdAsync(wishlist.PublicId, item, "owner");

        Assert.Equal(item.PublicId, retryResult.PublicId);
        await using var verificationContext = factory.CreateDbContext();
        Assert.Single(await verificationContext.WishlistItems.ToListAsync());
    }

    [Fact]
    public async Task AddItemToWishlistByPublicIdAsync_RejectsRequestKeyReuseWithDifferentItem()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var requestKey = Guid.NewGuid().ToString();
        await service.AddItemToWishlistByPublicIdAsync(
            wishlist.PublicId,
            new WishlistItemModel { PublicId = requestKey, Name = "Tea infuser" }, "owner");

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AddItemToWishlistByPublicIdAsync(
                wishlist.PublicId,
                new WishlistItemModel { PublicId = requestKey, Name = "Different item" }, "owner"));

        Assert.Equal("The item request key is already in use.", exception.Message);
    }

    [Fact]
    public async Task AddItemToWishlistByPublicIdAsync_RejectsRequestKeyReuseWithDifferentImage()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var requestKey = Guid.NewGuid().ToString();
        await service.AddItemToWishlistByPublicIdAsync(
            wishlist.PublicId,
            new WishlistItemModel
            {
                PublicId = requestKey,
                Name = "Tea infuser",
                Image = "https://example.com/first.jpg"
            }, "owner");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AddItemToWishlistByPublicIdAsync(
                wishlist.PublicId,
                new WishlistItemModel
                {
                    PublicId = requestKey,
                    Name = "Tea infuser",
                    Image = "https://example.com/second.jpg"
                }, "owner"));
    }

    [Fact]
    public async Task AddItemToWishlistByPublicIdAsync_RetryUsesOriginalRequestAfterItemUpdate()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var originalRequest = new WishlistItemModel
        {
            PublicId = Guid.NewGuid().ToString(),
            Name = "Tea infuser",
            Price = 12m
        };
        var createdItem = await service.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, originalRequest, "owner");
        await service.UpdateWishlistItemAsync(
            wishlist.Id,
            createdItem.Id,
            new WishlistItemModel { Id = createdItem.Id, Name = "Updated tea infuser", Price = 950m, PriceCurrency = "JPY", IsPrivate = true });

        var retryResult = await service.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, originalRequest, "owner");

        Assert.Equal(createdItem.Id, retryResult.Id);
        Assert.Equal("Tea infuser", retryResult.Name);
        // A replay must not reveal the price the owner set after making the idea private.
        Assert.Equal((12m, "USD", false), (retryResult.Price, retryResult.PriceCurrency, retryResult.IsPrivate));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AddItemToWishlistByPublicIdAsync(
                wishlist.PublicId,
                new WishlistItemModel
                {
                    PublicId = originalRequest.PublicId,
                    Name = "Updated tea infuser"
                }, "owner"));
    }

    [Fact]
    public async Task AddItemToWishlistByPublicIdAsync_RejectsRetryAfterItemDeletion()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var request = new WishlistItemModel
        {
            PublicId = Guid.NewGuid().ToString(),
            Name = "Tea infuser"
        };
        var createdItem = await service.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, request, "owner");
        await using (var context = factory.CreateDbContext())
        {
            var item = await context.WishlistItems.SingleAsync(existingItem => existingItem.Id == createdItem.Id);
            item.Deleted = true;
            await context.SaveChangesAsync();
        }

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, request, "owner"));

        Assert.Equal("The item request key is already in use.", exception.Message);
    }

    [Fact]
    public async Task AddItemToWishlistByPublicIdAsync_RejectsUnsupportedPricePrecision()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateService(factory).AddItemToWishlistByPublicIdAsync(
                wishlist.PublicId,
                new WishlistItemModel { Name = "Tea infuser", Price = 12.345m }, "owner"));

        Assert.Contains("two decimal places", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ItemCurrency_FollowsTheDefaultAtCreationAndSurvivesEditsAndRetries()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var request = new WishlistItemModel { PublicId = Guid.NewGuid().ToString(), Name = "Tea infuser", Price = 12.50m };
        var uah = new WishlistService(factory, new NoOpActivityService(), NullLogger<WishlistService>.Instance, new CurrencySettings("UAH"));
        var eur = new WishlistService(factory, new NoOpActivityService(), NullLogger<WishlistService>.Instance, new CurrencySettings("EUR"));
        var saved = await uah.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, request, "owner");
        Assert.Equal("UAH", saved.PriceCurrency);
        Assert.Equal(saved.Id, (await eur.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, request, "owner")).Id);
        await using (var context = factory.CreateDbContext())
        {
            Assert.Equal("UAH", (await context.WishlistItems.SingleAsync(item => item.Id == saved.Id)).PriceCurrency);
        }

        request.Price = 14m;
        Assert.Equal("UAH", (await eur.UpdateWishlistItemAsync(wishlist.Id, saved.Id, request)).PriceCurrency);
        request.PriceCurrency = " kwd ";
        request.Price = 14.005m;
        Assert.Equal("KWD", (await eur.UpdateWishlistItemAsync(wishlist.Id, saved.Id, request)).PriceCurrency);
        request.PriceCurrency = "JPY";
        await Assert.ThrowsAsync<ArgumentException>(() => eur.UpdateWishlistItemAsync(wishlist.Id, saved.Id, request));
        request.Price = null;
        Assert.Null((await eur.UpdateWishlistItemAsync(wishlist.Id, saved.Id, request)).PriceCurrency);
    }

    [Theory]
    [InlineData("", null, "Give the idea a name.")]
    [InlineData("   ", null, "Give the idea a name.")]
    [InlineData("Tea infuser", "-0.01", "Price cannot be negative.")]
    public async Task ItemWrites_RejectBlankNamesAndNegativePrices(string name, string? price, string expectedMessage)
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var invalid = new WishlistItemModel { Name = name, Price = price is null ? null : decimal.Parse(price, CultureInfo.InvariantCulture) };
        var added = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AddItemToWishlistByPublicIdAsync(wishlist.PublicId, invalid, "owner"));
        Assert.StartsWith(expectedMessage, added.Message, StringComparison.Ordinal);

        var existing = await service.AddItemToWishlistByPublicIdAsync(
            wishlist.PublicId,
            new WishlistItemModel { Name = "Valid idea", Price = 0m }, "owner");
        var updated = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.UpdateWishlistItemAsync(wishlist.Id, existing.Id, invalid));
        Assert.StartsWith(expectedMessage, updated.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WishlistWrites_RejectBlankNames(string name)
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var created = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateWishlistAsync(new WishlistModel { Name = name }, wishlist.OwnerId));
        Assert.StartsWith("Give the wishlist a name.", created.Message, StringComparison.Ordinal);

        var updated = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.UpdateWishlistByPublicIdAsync(wishlist.PublicId, new WishlistModel { Name = name }, wishlist.OwnerId));
        Assert.StartsWith("Give the wishlist a name.", updated.Message, StringComparison.Ordinal);

        await using var verify = factory.CreateDbContext();
        Assert.Equal(1, await verify.Wishlists.CountAsync());
    }

    [Fact]
    public async Task WishlistWrites_TrimNames()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var created = await service.CreateWishlistAsync(new WishlistModel { Name = "  Holiday ideas  " }, wishlist.OwnerId);
        Assert.Equal("Holiday ideas", created.Name);

        var updated = await service.UpdateWishlistByPublicIdAsync(
            wishlist.PublicId,
            new WishlistModel { Id = wishlist.Id, PublicId = wishlist.PublicId, OwnerId = wishlist.OwnerId, Name = "  Birthday  " },
            wishlist.OwnerId);
        Assert.Equal("Birthday", updated.Name);
    }

    [Fact]
    public async Task UpdateWishlistByPublicIdAsync_AcceptsModelWithoutSerializedInternalId()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        await using (var context = factory.CreateDbContext())
        {
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var updated = await service.UpdateWishlistByPublicIdAsync(
            wishlist.PublicId,
            new WishlistModel { PublicId = wishlist.PublicId, Name = "Shared with some", IsFriendsOnly = true },
            wishlist.OwnerId);

        Assert.Equal("Shared with some", updated.Name);
        await using var verify = factory.CreateDbContext();
        var saved = await verify.Wishlists.SingleAsync(w => w.PublicId == wishlist.PublicId);
        Assert.Equal(wishlist.Id, saved.Id);
        Assert.True(saved.IsFriendsOnly);
    }

    [Fact]
    public async Task GetWishlistItemsByPublicIdAsync_IncludesActiveComments()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var commenter = new ApplicationUser { Id = "friend", UserName = "friend" };
        var commented = new WishlistItem { Name = "Tea infuser", Wishlist = wishlist, OrderIndex = 0 };
        var quiet = new WishlistItem { Name = "Mug", Wishlist = wishlist, OrderIndex = 1 };
        await using (var context = factory.CreateDbContext())
        {
            context.Users.Add(commenter);
            context.WishlistItems.AddRange(commented, quiet);
            context.ItemComments.AddRange(
                new ItemComment { WishlistItem = commented, UserId = commenter.Id, Text = "Great pick" },
                new ItemComment { WishlistItem = commented, UserId = commenter.Id, Text = "Removed", Deleted = true });
            await context.SaveChangesAsync();
        }

        var items = (await CreateService(factory).GetWishlistItemsByPublicIdAsync(wishlist.PublicId, wishlist.OwnerId)).ToList();

        var withComments = Assert.Single(items, item => item.Id == commented.Id);
        Assert.Equal("Great pick", Assert.Single(withComments.Comments).Text);
        Assert.Empty(Assert.Single(items, item => item.Id == quiet.Id).Comments);
    }

    [Fact]
    public async Task GetWishlistItemsByPublicIdAsync_OmitsCommenterEmails()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var commenter = new ApplicationUser { Id = "friend", UserName = "friend@example.com", Email = "friend@example.com" };
        var item = new WishlistItem { Name = "Tea infuser", Wishlist = wishlist };
        await using (var context = factory.CreateDbContext())
        {
            context.Users.Add(commenter);
            context.WishlistItems.Add(item);
            context.ItemComments.Add(new ItemComment { WishlistItem = item, UserId = commenter.Id, Text = "Great pick" });
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var listed = Assert.Single(Assert.Single(await service.GetWishlistItemsByPublicIdAsync(wishlist.PublicId, wishlist.OwnerId)).Comments);
        var threaded = Assert.Single(await service.GetItemCommentsByPublicIdAsync(wishlist.PublicId, item.Id, wishlist.OwnerId));

        Assert.Equal("OpenWish member", listed.User?.UserName);
        Assert.Equal("OpenWish member", threaded.User?.UserName);
        Assert.Equal(string.Empty, listed.User?.Email);
        Assert.Equal(string.Empty, threaded.User?.Email);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task EventMembers_SeeSharedEventListsButNotPrivateOnes(bool isPrivate, bool expected)
    {
        var factory = CreateFactory();
        int wishlistId;
        await using (var context = factory.CreateDbContext())
        {
            var organizer = new ApplicationUser { Id = "organizer", UserName = "organizer" };
            var member = new ApplicationUser { Id = "member", UserName = "member" };
            var holiday = new Event { Name = "Holiday", CreatedBy = organizer };
            holiday.EventUsers.Add(new EventUser { User = member, UserId = member.Id, Status = "Accepted" });
            var wishlist = new Wishlist { Name = "Holiday ideas", OwnerId = organizer.Id, Event = holiday, IsPrivate = isPrivate, IsFriendsOnly = !isPrivate };
            context.Users.AddRange(organizer, member);
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
            wishlistId = wishlist.Id;
        }

        Assert.Equal(expected, await CreateService(factory).CanUserAccessWishlistAsync(wishlistId, "member"));
        await using var verificationContext = factory.CreateDbContext();
        Assert.Equal(expected, (await WishlistService.GetAccessibleWishlistIdsAsync(verificationContext, "member", [wishlistId])).Contains(wishlistId));
    }

    [Fact]
    public async Task UpdateWishlistItemAsync_PreservesPublicId()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var item = new WishlistItem { Name = "Tea infuser", Wishlist = wishlist };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(item);
            await context.SaveChangesAsync();
        }

        var originalPublicId = item.PublicId;
        var result = await CreateService(factory).UpdateWishlistItemAsync(
            wishlist.Id,
            item.Id,
            new WishlistItemModel
            {
                Id = item.Id,
                PublicId = Guid.NewGuid().ToString(),
                Name = "Updated tea infuser"
            });

        Assert.Equal(originalPublicId, result.PublicId);
        await using var verificationContext = factory.CreateDbContext();
        Assert.Equal(originalPublicId, (await verificationContext.WishlistItems.SingleAsync()).PublicId);
    }

    [Fact]
    public async Task UpdateWishlistItemAsync_DoesNotAllowGenericUpdatesToChangePinning()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var item = new WishlistItem
        {
            Name = "Tea infuser",
            Wishlist = wishlist,
            IsPinned = true
        };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(item);
            await context.SaveChangesAsync();
        }

        var updated = await CreateService(factory).UpdateWishlistItemAsync(
            wishlist.Id,
            item.Id,
            new WishlistItemModel { Id = item.Id, Name = "Updated tea infuser", IsPinned = false });

        Assert.True(updated.IsPinned);
        await using var verificationContext = factory.CreateDbContext();
        Assert.True((await verificationContext.WishlistItems.SingleAsync()).IsPinned);
    }

    [Fact]
    public async Task UpdateWishlistItemAsync_PreservesExistingOrderIndex()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var item = new WishlistItem { Name = "Tea infuser", Wishlist = wishlist, OrderIndex = 3 };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(item);
            await context.SaveChangesAsync();
        }

        var updated = await CreateService(factory).UpdateWishlistItemAsync(
            wishlist.Id,
            item.Id,
            new WishlistItemModel { Id = item.Id, Name = "Updated tea infuser" });

        Assert.Equal(3, updated.OrderIndex);
        await using var verificationContext = factory.CreateDbContext();
        Assert.Equal(3, (await verificationContext.WishlistItems.SingleAsync()).OrderIndex);
    }

    [Fact]
    public async Task ReorderWishlistItemsByPublicIdAsync_PersistsExactOwnerOrderAndPinning()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var first = new WishlistItem { Name = "First", Wishlist = wishlist, OrderIndex = 0 };
        var second = new WishlistItem { Name = "Second", Wishlist = wishlist, OrderIndex = 1 };
        var privateItem = new WishlistItem
        {
            Name = "Private",
            Wishlist = wishlist,
            OrderIndex = 2,
            IsPrivate = true
        };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.AddRange(first, second, privateItem);
            context.WishlistPermissions.Add(new WishlistPermission { Wishlist = wishlist, UserId = "shopper", PermissionType = "View" });
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        var reordered = await service.ReorderWishlistItemsByPublicIdAsync(
            wishlist.PublicId,
            new ReorderWishlistItemsRequest { OrderedItemPublicIds = [second.PublicId, first.PublicId, privateItem.PublicId] }, "owner");

        Assert.Equal([second.Id, first.Id, privateItem.Id], reordered.Select(item => item.Id));

        var pinned = await service.UpdateWishlistItemPinByPublicIdAsync(wishlist.PublicId, privateItem.PublicId, true, "owner");
        Assert.True(pinned.IsPinned);

        var shopperItems = await service.GetWishlistItemsByPublicIdAsync(wishlist.PublicId, "shopper");
        Assert.Equal([second.Id, first.Id], shopperItems.Select(item => item.Id));

        var ownerItems = await service.GetWishlistItemsByPublicIdAsync(wishlist.PublicId, "owner");
        Assert.Equal([privateItem.Id, second.Id, first.Id], ownerItems.Select(item => item.Id));
        await using var verificationContext = factory.CreateDbContext();
        Assert.Equal(0, (await verificationContext.WishlistItems.FindAsync(second.Id))!.OrderIndex);
        Assert.Equal(1, (await verificationContext.WishlistItems.FindAsync(first.Id))!.OrderIndex);
        Assert.Equal(2, (await verificationContext.WishlistItems.FindAsync(privateItem.Id))!.OrderIndex);
    }

    [Fact]
    public async Task ReorderWishlistItemsByPublicIdAsync_RejectsMissingOrDuplicateActiveItems()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var first = new WishlistItem { Name = "First", Wishlist = wishlist, OrderIndex = 0 };
        var second = new WishlistItem { Name = "Second", Wishlist = wishlist, OrderIndex = 1 };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.AddRange(first, second);
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReorderWishlistItemsByPublicIdAsync(
            wishlist.PublicId,
            new ReorderWishlistItemsRequest { OrderedItemPublicIds = [first.PublicId, first.PublicId] }, "owner"));

        await using var verificationContext = factory.CreateDbContext();
        Assert.Equal(
            [first.Id, second.Id],
            (await verificationContext.WishlistItems.OrderBy(item => item.OrderIndex).ToListAsync())
                .Select(item => item.Id));
    }

    [Fact]
    public async Task ReorderWishlistItemsByPublicIdAsync_PreservesHiddenOwnerItems()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var first = new WishlistItem { Name = "First", Wishlist = wishlist, OrderIndex = 0 };
        var surprise = new WishlistItem
        {
            Name = "Surprise",
            Wishlist = wishlist,
            OrderIndex = 1,
            IsHiddenFromOwner = true
        };
        var second = new WishlistItem { Name = "Second", Wishlist = wishlist, OrderIndex = 2 };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.AddRange(first, surprise, second);
            await context.SaveChangesAsync();
        }

        var reordered = await CreateService(factory).ReorderWishlistItemsByPublicIdAsync(
            wishlist.PublicId,
            new ReorderWishlistItemsRequest { OrderedItemPublicIds = [second.PublicId, first.PublicId] }, "owner");

        Assert.Equal(["Second", "First"], reordered.Select(item => item.Name));
        await using (var verificationContext = factory.CreateDbContext())
        {
            Assert.Equal(
                ["Second", "Surprise", "First"],
                (await verificationContext.WishlistItems.OrderBy(item => item.OrderIndex).ToListAsync())
                    .Select(item => item.Name));
        }
        var ownerItems = await CreateService(factory).GetWishlistItemsByPublicIdAsync(wishlist.PublicId, "owner");
        Assert.Equal(["Second", "First"], ownerItems.Select(item => item.Name));
    }

    [Fact]
    public async Task UpdateWishlistItemPinByPublicIdAsync_RejectsHiddenOwnerItem()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var surprise = new WishlistItem
        {
            Name = "Surprise",
            Wishlist = wishlist,
            IsHiddenFromOwner = true
        };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(surprise);
            await context.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            CreateService(factory).UpdateWishlistItemPinByPublicIdAsync(wishlist.PublicId, surprise.PublicId, true, "owner"));

        await using var verificationContext = factory.CreateDbContext();
        Assert.False((await verificationContext.WishlistItems.SingleAsync()).IsPinned);
    }

    [Fact]
    public async Task ConfirmWishlistItemStillWantedByPublicIdAsync_RefreshesTheIdeaForTheOwnerOnly()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var oldDate = DateTimeOffset.UtcNow.AddDays(-400);
        var item = new WishlistItem { Name = "Old idea", Wishlist = wishlist, UpdatedOn = oldDate };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(item);
            await context.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            CreateService(factory).ConfirmWishlistItemStillWantedByPublicIdAsync(wishlist.PublicId, item.PublicId, "someone-else"));
        await using (var unchanged = factory.CreateDbContext())
        {
            Assert.Equal(oldDate, (await unchanged.WishlistItems.SingleAsync()).UpdatedOn);
        }

        var saved = await CreateService(factory).ConfirmWishlistItemStillWantedByPublicIdAsync(wishlist.PublicId, item.PublicId, "owner");

        Assert.True(saved.UpdatedOn > DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Empty(WishlistFreshness.GetStaleItems([saved], DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task RemoveItemFromWishlistByPublicIdAsync_RechecksEditAccess()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var item = new WishlistItem { Name = "Tea infuser", Wishlist = wishlist };
        var permission = new WishlistPermission { Wishlist = wishlist, UserId = "editor", PermissionType = "Edit" };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(item);
            context.WishlistPermissions.Add(permission);
            await context.SaveChangesAsync();
        }

        await using (var context = factory.CreateDbContext())
        {
            (await context.WishlistPermissions.SingleAsync()).Deleted = true;
            await context.SaveChangesAsync();
        }

        var service = CreateService(factory);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RemoveItemFromWishlistByPublicIdAsync(wishlist.PublicId, item.PublicId, "editor"));
        await using (var verificationContext = factory.CreateDbContext())
        {
            Assert.False((await verificationContext.WishlistItems.SingleAsync()).Deleted);
        }

    }

    [Fact]
    public async Task RemoveItemFromWishlistAsync_ReconcilesAlreadyDeletedItem()
    {
        var factory = CreateFactory();
        var wishlist = CreateWishlist();
        var item = new WishlistItem
        {
            Name = "Tea infuser",
            Wishlist = wishlist,
            Deleted = true
        };
        await using (var context = factory.CreateDbContext())
        {
            context.WishlistItems.Add(item);
            await context.SaveChangesAsync();
        }

        var result = await CreateService(factory).RemoveItemFromWishlistAsync(wishlist.Id, item.Id);

        Assert.True(result);
        await using var verificationContext = factory.CreateDbContext();
        Assert.True((await verificationContext.WishlistItems.SingleAsync()).Deleted);
    }

    [Fact]
    public async Task GetEditableWishlistsAsync_MatchesEditPermissionsInOneCall()
    {
        var factory = CreateFactory();
        int[] wishlistIds;
        await using (var context = factory.CreateDbContext())
        {
            var organizer = new ApplicationUser { Id = "organizer", UserName = "organizer" };
            var member = new ApplicationUser { Id = "member", UserName = "member" };
            var acceptedEvent = new Event { Name = "Holiday", CreatedBy = organizer };
            acceptedEvent.EventUsers.Add(new EventUser { User = member, UserId = member.Id, Status = "Accepted" });
            var pendingEvent = new Event { Name = "Birthday", CreatedBy = organizer };
            pendingEvent.EventUsers.Add(new EventUser { User = member, UserId = member.Id, Status = "Pending" });

            Wishlist createList(string name, string ownerId, Event? eventEntity = null, bool collaborative = false, bool deleted = false, bool isPrivate = false) =>
                new() { Name = name, OwnerId = ownerId, Event = eventEntity, IsCollaborative = collaborative, Deleted = deleted, IsPrivate = isPrivate };
            var own = createList("Own", member.Id);
            var deletedOwn = createList("Deleted own", member.Id, deleted: true);
            var sharedEdit = createList("Shared edit", "friend");
            var sharedAdmin = createList("Shared admin", "friend");
            var sharedView = createList("Shared view", "friend");
            var revokedEdit = createList("Revoked edit", "friend");
            var eventCollaborative = createList("Event group gift", organizer.Id, acceptedEvent, collaborative: true);
            var eventNotCollaborative = createList("Organizer list", organizer.Id, acceptedEvent);
            var pendingCollaborative = createList("Pending group gift", organizer.Id, pendingEvent, collaborative: true);
            var privateCollaborative = createList("Private group gift", organizer.Id, acceptedEvent, collaborative: true, isPrivate: true);
            var privateSharedEdit = createList("Private shared edit", organizer.Id, acceptedEvent, collaborative: true, isPrivate: true);
            var unrelated = createList("Someone else", "stranger");
            Wishlist[] wishlists =
            [
                own, deletedOwn, sharedEdit, sharedAdmin, sharedView, revokedEdit,
                eventCollaborative, eventNotCollaborative, pendingCollaborative, privateCollaborative, privateSharedEdit, unrelated
            ];
            context.Users.AddRange(
                organizer,
                member,
                new ApplicationUser { Id = "friend", UserName = "friend" },
                new ApplicationUser { Id = "stranger", UserName = "stranger" });
            context.Wishlists.AddRange(wishlists);
            context.WishlistPermissions.AddRange(
                new WishlistPermission { Wishlist = sharedEdit, UserId = member.Id, PermissionType = "Edit" },
                new WishlistPermission { Wishlist = privateSharedEdit, UserId = member.Id, PermissionType = "Edit" },
                new WishlistPermission { Wishlist = sharedAdmin, UserId = member.Id, PermissionType = "Admin" },
                new WishlistPermission { Wishlist = sharedView, UserId = member.Id, PermissionType = "View" },
                new WishlistPermission { Wishlist = revokedEdit, UserId = member.Id, PermissionType = "Edit", Deleted = true });
            await context.SaveChangesAsync();
            wishlistIds = wishlists.Select(wishlist => wishlist.Id).ToArray();
        }

        var service = CreateService(factory);
        var editable = await service.GetEditableWishlistsAsync("member");

        Assert.Equal(
            ["Event group gift", "Own", "Private shared edit", "Shared admin", "Shared edit"],
            editable.Select(wishlist => wishlist.Name).Order(StringComparer.Ordinal));
        var editableIds = editable.Select(wishlist => wishlist.Id).ToHashSet();
        foreach (var wishlistId in wishlistIds)
        {
            Assert.Equal(await service.CanUserEditWishlistAsync(wishlistId, "member"), editableIds.Contains(wishlistId));
        }
    }

    private static TestDbContextFactory CreateFactory() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static Wishlist CreateWishlist() => new()
    {
        Name = "Private wishlist",
        OwnerId = "owner",
        IsPrivate = true,
        IsCollaborative = true
    };

    private WishlistService CreateService(TestDbContextFactory factory) =>
        new(
            factory,
            new NoOpActivityService(),
            NullLogger<WishlistService>.Instance);

    private sealed class TestDbContextFactory(DbContextOptions<ApplicationDbContext> options)
        : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }

    internal sealed class NoOpActivityService : IActivityService
    {
        public Task<ActivityLogModel> LogActivityAsync(
            string userId,
            string activityType,
            string description,
            int? wishlistId = null,
            int? wishlistItemId = null) =>
            Task.FromResult(new ActivityLogModel());

        public Task<IEnumerable<ActivityLogModel>> GetUserActivityFeedAsync(
            string userId,
            int count = 20,
            int skip = 0) =>
            Task.FromResult<IEnumerable<ActivityLogModel>>([]);

        public Task<IEnumerable<ActivityLogModel>> GetFriendsActivityFeedAsync(
            string userId,
            int count = 20,
            int skip = 0) =>
            Task.FromResult<IEnumerable<ActivityLogModel>>([]);

        public Task<IEnumerable<ActivityLogModel>> GetWishlistActivityAsync(
            int wishlistId,
            string requestingUserId,
            int count = 20,
            int skip = 0) =>
            Task.FromResult<IEnumerable<ActivityLogModel>>([]);
    }

    private sealed class ThrowingActivityService : IActivityService
    {
        public Task<ActivityLogModel> LogActivityAsync(
            string userId,
            string activityType,
            string description,
            int? wishlistId = null,
            int? wishlistItemId = null) =>
            throw new InvalidOperationException("Simulated post-commit failure.");

        public Task<IEnumerable<ActivityLogModel>> GetUserActivityFeedAsync(
            string userId,
            int count = 20,
            int skip = 0) =>
            throw new NotSupportedException();

        public Task<IEnumerable<ActivityLogModel>> GetFriendsActivityFeedAsync(
            string userId,
            int count = 20,
            int skip = 0) =>
            throw new NotSupportedException();

        public Task<IEnumerable<ActivityLogModel>> GetWishlistActivityAsync(
            int wishlistId,
            string requestingUserId,
            int count = 20,
            int skip = 0) =>
            throw new NotSupportedException();
    }
}