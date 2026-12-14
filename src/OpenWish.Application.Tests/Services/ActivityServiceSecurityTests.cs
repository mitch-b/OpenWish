using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWish.Application.Services;
using OpenWish.Data;
using OpenWish.Data.Entities;
using Xunit;

namespace OpenWish.Application.Tests.Services;

public class ActivityServiceSecurityTests
{
    [Fact]
    public async Task GetWishlistActivityAsync_HidesOwnerHiddenItemsAndAnonymousReservations()
    {
        var factory = CreateFactory();
        var (wishlistId, actorId) = await SeedActivityDataAsync(factory);
        var service = new ActivityService(factory);

        var ownerActivities = await service.GetWishlistActivityAsync(wishlistId, "owner");
        var actorActivities = await service.GetWishlistActivityAsync(wishlistId, actorId);

        Assert.Empty(ownerActivities);
        Assert.Equal(3, actorActivities.Count());
    }

    [Fact]
    public async Task GetWishlistActivityAsync_ReturnsNothingToUsersWithoutWishlistAccess()
    {
        var factory = CreateFactory();
        var (wishlistId, _) = await SeedActivityDataAsync(factory);

        Assert.Empty(await new ActivityService(factory).GetWishlistActivityAsync(wishlistId, "stranger"));
    }

    [Fact]
    public async Task GetWishlistActivityAsync_ClampsPaging()
    {
        var factory = CreateFactory();
        var (wishlistId, actorId) = await SeedActivityDataAsync(factory);
        var service = new ActivityService(factory);

        Assert.Single(await service.GetWishlistActivityAsync(wishlistId, actorId, count: 0));
        Assert.Equal(
            (await service.GetWishlistActivityAsync(wishlistId, actorId)).Select(activity => activity.Id),
            (await service.GetWishlistActivityAsync(wishlistId, actorId, count: 1000, skip: -5)).Select(activity => activity.Id));
    }

    [Fact]
    public async Task GetWishlistActivityAsync_ExcludesRemovedItemsBeforePagination()
    {
        var factory = CreateFactory();
        var (wishlistId, actorId) = await SeedActivityDataAsync(factory);
        await using (var context = factory.CreateDbContext())
        {
            var removedItem = await context.WishlistItems.SingleAsync(item => item.Name == "Surprise");
            removedItem.Deleted = true;
            var removedActivity = await context.ActivityLogs.SingleAsync(activity => activity.WishlistItemId == removedItem.Id);
            removedActivity.CreatedOn = DateTimeOffset.UtcNow.AddMinutes(1);
            await context.SaveChangesAsync();
        }

        var service = new ActivityService(factory);
        var activities = await service.GetWishlistActivityAsync(wishlistId, actorId, count: 2);

        Assert.Equal(2, activities.Count());
        Assert.DoesNotContain(activities, activity => activity.Description == "Added surprise");
        Assert.Empty(await service.GetWishlistActivityAsync(wishlistId, "owner"));
    }

    [Fact]
    public async Task ActivityFeeds_HideReceivedItemsFromEveryoneButTheOwner()
    {
        var factory = CreateFactory();
        var (wishlistId, actorId) = await SeedActivityDataAsync(factory);
        await using (var context = factory.CreateDbContext())
        {
            var wishlist = await context.Wishlists.SingleAsync();
            context.Friends.Add(new Friend { UserId = "viewer", FriendUserId = "actor" });
            context.WishlistPermissions.Add(new WishlistPermission { WishlistId = wishlist.Id, UserId = "viewer", PermissionType = "View" });
            foreach (var item in context.WishlistItems)
            {
                item.ReceivedOn = DateTimeOffset.UtcNow;
            }

            await context.SaveChangesAsync();
        }

        var service = new ActivityService(factory);

        Assert.Empty(await service.GetFriendsActivityFeedAsync("viewer"));
        Assert.DoesNotContain(await service.GetWishlistActivityAsync(wishlistId, actorId), activity => activity.WishlistItemId.HasValue);
    }

    [Fact]
    public async Task GetFriendsActivityFeedAsync_HidesAnonymousReservationActor()
    {
        var factory = CreateFactory();
        await SeedActivityDataAsync(factory);
        await using (var context = factory.CreateDbContext())
        {
            var wishlist = await context.Wishlists.SingleAsync();
            context.Friends.Add(new Friend { UserId = "viewer", FriendUserId = "actor" });
            context.WishlistPermissions.Add(new WishlistPermission
            {
                WishlistId = wishlist.Id,
                UserId = "viewer",
                PermissionType = "View"
            });
            await context.SaveChangesAsync();
        }
        var service = new ActivityService(factory);

        var activities = await service.GetFriendsActivityFeedAsync("viewer");

        Assert.Equal(2, activities.Count());
        Assert.Contains(activities, activity => activity.Description == "Reserved visible gift");
        Assert.DoesNotContain(activities, activity => activity.Description == "Reserved gift");
    }

    [Fact]
    public async Task GetFriendsActivityFeed_HidesAllReservationsFromWishlistOwner()
    {
        var factory = CreateFactory();
        await SeedActivityDataAsync(factory);
        await using (var context = factory.CreateDbContext())
        {
            context.Friends.Add(new Friend { UserId = "owner", FriendUserId = "actor" });
            await context.SaveChangesAsync();
        }
        var service = new ActivityService(factory);

        var activities = await service.GetFriendsActivityFeedAsync("owner");

        Assert.Empty(activities);
    }

    [Fact]
    public async Task GetUserActivityFeedAsync_ExcludesSoftDeletedActivity()
    {
        var factory = CreateFactory();
        await using (var context = factory.CreateDbContext())
        {
            context.Users.AddRange(
                new ApplicationUser { Id = "owner", UserName = "owner" },
                new ApplicationUser { Id = "other", UserName = "other" });
            context.ActivityLogs.AddRange(
                new ActivityLog { UserId = "owner", ActivityType = "ItemAdded", Description = "Visible" },
                new ActivityLog { UserId = "owner", ActivityType = "ItemAdded", Description = "Removed", Deleted = true },
                new ActivityLog { UserId = "other", ActivityType = "ItemAdded", Description = "Other" });
            await context.SaveChangesAsync();
        }

        var activities = await new ActivityService(factory).GetUserActivityFeedAsync("owner");

        Assert.Equal("Visible", Assert.Single(activities).Description);
    }

    [Fact]
    public async Task GetUserActivityFeedAsync_FiltersSurprisesBeforePagination()
    {
        var factory = CreateFactory();
        var now = new DateTimeOffset(2026, 10, 4, 0, 0, 0, TimeSpan.Zero);
        await using (var context = factory.CreateDbContext())
        {
            var owner = new ApplicationUser { Id = "owner", UserName = "owner" };
            var wishlist = new Wishlist { Name = "List", Owner = owner, OwnerId = owner.Id };
            var hidden = new WishlistItem { Name = "Surprise gift", Wishlist = wishlist, IsHiddenFromOwner = true };
            var removed = new WishlistItem
            {
                Name = "Removed surprise",
                Wishlist = wishlist,
                IsHiddenFromOwner = true,
                Deleted = true
            };
            var visible = new WishlistItem { Name = "Visible gift", Wishlist = wishlist, IsPrivate = true };
            context.ActivityLogs.AddRange(
                new ActivityLog
                {
                    User = owner,
                    Wishlist = wishlist,
                    WishlistItem = hidden,
                    ActivityType = "ItemAdded",
                    Description = "Added surprise gift",
                    CreatedOn = now.AddMinutes(2)
                },
                new ActivityLog
                {
                    User = owner,
                    Wishlist = wishlist,
                    WishlistItem = removed,
                    ActivityType = "ItemRemoved",
                    Description = "Removed surprise gift",
                    CreatedOn = now.AddMinutes(1)
                },
                new ActivityLog
                {
                    User = owner,
                    Wishlist = wishlist,
                    WishlistItem = visible,
                    ActivityType = "ItemAdded",
                    Description = "Added visible gift",
                    CreatedOn = now
                });
            await context.SaveChangesAsync();
        }

        var service = new ActivityService(factory);
        var activity = Assert.Single(await service.GetUserActivityFeedAsync("owner", count: 1));
        Assert.Equal("Added visible gift", activity.Description);
        Assert.Equal("Visible gift", activity.WishlistItem?.Name);
        Assert.DoesNotContain(activity.Wishlist?.Items ?? [], item => item.IsHiddenFromOwner);
        Assert.Empty(await service.GetUserActivityFeedAsync("owner", skip: 1));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task GetUserActivityFeedAsync_HidesItemHistoryAfterWishlistAccessIsRevoked(bool revoked, int expectedCount)
    {
        var factory = CreateFactory();
        await using (var context = factory.CreateDbContext())
        {
            var owner = new ApplicationUser { Id = "owner", UserName = "owner" };
            var shopper = new ApplicationUser { Id = "shopper", UserName = "shopper" };
            var wishlist = new Wishlist { Name = "List", Owner = owner, OwnerId = owner.Id, IsFriendsOnly = true };
            var item = new WishlistItem { Name = "Renamed after revocation", Wishlist = wishlist };
            context.WishlistPermissions.Add(new WishlistPermission
            {
                Wishlist = wishlist,
                User = shopper,
                PermissionType = "View",
                Deleted = revoked
            });
            context.ActivityLogs.Add(new ActivityLog
            {
                User = shopper,
                Wishlist = wishlist,
                WishlistItem = item,
                ActivityType = "CommentAdded",
                Description = "Commented on item"
            });
            await context.SaveChangesAsync();
        }

        var activities = await new ActivityService(factory).GetUserActivityFeedAsync("shopper");

        Assert.Equal(expectedCount, activities.Count());
    }

    [Fact]
    public async Task GetUserActivityFeedAsync_HidesRemovedWishlistHistoryButKeepsDeletion()
    {
        var factory = CreateFactory();
        var now = new DateTimeOffset(2026, 10, 4, 0, 0, 0, TimeSpan.Zero);
        await using (var context = factory.CreateDbContext())
        {
            context.Users.Add(new ApplicationUser { Id = "owner", UserName = "owner" });
            var wishlist = new Wishlist { Name = "Old list", OwnerId = "owner", Deleted = true };
            context.Wishlists.Add(wishlist);
            context.ActivityLogs.AddRange(
                new ActivityLog { UserId = "owner", Wishlist = wishlist, ActivityType = "WishlistCreated", Description = "Created", CreatedOn = now.AddMinutes(2) },
                new ActivityLog { UserId = "owner", Wishlist = wishlist, ActivityType = "WishlistDeleted", Description = "Deleted", CreatedOn = now.AddMinutes(1) },
                new ActivityLog { UserId = "owner", ActivityType = "FriendAdded", Description = "Friend added", CreatedOn = now });
            await context.SaveChangesAsync();
        }

        var activities = await new ActivityService(factory).GetUserActivityFeedAsync("owner", count: 2);

        Assert.Equal(2, activities.Count());
        Assert.Contains(activities, activity => activity.Description == "Deleted");
        Assert.Contains(activities, activity => activity.Description == "Friend added");
    }

    [Fact]
    public async Task GetUserActivityFeedAsync_HidesRemovedItemHistoryButKeepsRemoval()
    {
        var factory = CreateFactory();
        var now = new DateTimeOffset(2026, 10, 4, 0, 0, 0, TimeSpan.Zero);
        await using (var context = factory.CreateDbContext())
        {
            context.Users.Add(new ApplicationUser { Id = "owner", UserName = "owner" });
            var wishlist = new Wishlist { Name = "List", OwnerId = "owner" };
            var item = new WishlistItem { Name = "Removed gift", Wishlist = wishlist, Deleted = true };
            var other = new WishlistItem { Name = "Current gift", Wishlist = wishlist };
            context.ActivityLogs.AddRange(
                new ActivityLog { UserId = "owner", Wishlist = wishlist, WishlistItem = item, ActivityType = "ItemAdded", Description = "Added removed gift", CreatedOn = now.AddMinutes(2) },
                new ActivityLog { UserId = "owner", Wishlist = wishlist, WishlistItem = item, ActivityType = "ItemRemoved", Description = "Removed gift", CreatedOn = now.AddMinutes(1) },
                new ActivityLog { UserId = "owner", Wishlist = wishlist, WishlistItem = other, ActivityType = "ItemAdded", Description = "Added current gift", CreatedOn = now });
            await context.SaveChangesAsync();
        }

        var activities = await new ActivityService(factory).GetUserActivityFeedAsync("owner", count: 2);

        Assert.Equal(2, activities.Count());
        Assert.Contains(activities, activity => activity.Description == "Removed gift");
        Assert.Contains(activities, activity => activity.Description == "Added current gift");
        Assert.DoesNotContain(activities, activity => activity.Description == "Added removed gift");
    }

    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public async Task GetFriendsActivityFeedAsync_ExcludesRemovedWishlistOrItem(
        bool wishlistDeleted, bool itemDeleted, int expectedCount)
    {
        var factory = CreateFactory();
        await SeedActivityDataAsync(factory);
        await using (var context = factory.CreateDbContext())
        {
            context.Friends.Add(new Friend { UserId = "viewer", FriendUserId = "actor" });
            var wishlist = await context.Wishlists.SingleAsync();
            context.WishlistPermissions.Add(new WishlistPermission
            {
                WishlistId = wishlist.Id,
                UserId = "viewer",
                PermissionType = "View"
            });
            wishlist.Deleted = wishlistDeleted;
            if (itemDeleted)
            {
                foreach (var item in context.WishlistItems)
                {
                    item.Deleted = true;
                }
            }
            await context.SaveChangesAsync();
        }

        var activities = await new ActivityService(factory).GetFriendsActivityFeedAsync("viewer");

        Assert.Equal(expectedCount, activities.Count());
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    public async Task GetFriendsActivityFeedAsync_HidesPrivateEventListsFromEventMembers(bool isPrivate, int expectedCount)
    {
        var factory = CreateFactory();
        await SeedActivityDataAsync(factory);
        await using (var context = factory.CreateDbContext())
        {
            context.Friends.Add(new Friend { UserId = "viewer", FriendUserId = "actor" });
            var owner = await context.Users.SingleAsync(user => user.Id == "owner");
            var holiday = new Event { Name = "Holiday", CreatedBy = owner };
            holiday.EventUsers.Add(new EventUser { UserId = "viewer", Status = "Accepted" });
            var wishlist = await context.Wishlists.SingleAsync();
            wishlist.Event = holiday;
            wishlist.IsPrivate = isPrivate;
            await context.SaveChangesAsync();
        }

        var activities = await new ActivityService(factory).GetFriendsActivityFeedAsync("viewer");

        Assert.Equal(expectedCount, activities.Count());
    }

    private static async Task<(int WishlistId, string ActorId)> SeedActivityDataAsync(TestDbContextFactory factory)
    {
        const string actorId = "actor";
        await using var context = factory.CreateDbContext();
        var owner = new ApplicationUser { Id = "owner", UserName = "owner" };
        var actor = new ApplicationUser { Id = actorId, UserName = actorId };
        var wishlist = new Wishlist
        {
            Name = "Wishlist",
            Owner = owner,
            OwnerId = owner.Id
        };
        var hiddenItem = new WishlistItem
        {
            Name = "Surprise",
            Wishlist = wishlist,
            IsHiddenFromOwner = true
        };
        var reservedItem = new WishlistItem
        {
            Name = "Reserved gift",
            Wishlist = wishlist
        };
        var visibleReservedItem = new WishlistItem
        {
            Name = "Visible reserved gift",
            Wishlist = wishlist
        };
        context.AddRange(owner, actor, wishlist, hiddenItem, reservedItem, visibleReservedItem);
        context.WishlistPermissions.Add(new WishlistPermission { Wishlist = wishlist, UserId = actorId, PermissionType = "View" });
        context.ActivityLogs.AddRange(
            new ActivityLog
            {
                User = actor,
                UserId = actorId,
                ActivityType = "ItemAdded",
                Description = "Added surprise",
                Wishlist = wishlist,
                WishlistItem = hiddenItem
            },
            new ActivityLog
            {
                User = actor,
                UserId = actorId,
                ActivityType = "ItemReserved",
                Description = "Reserved gift",
                Wishlist = wishlist,
                WishlistItem = reservedItem
            },
            new ActivityLog
            {
                User = actor,
                UserId = actorId,
                ActivityType = "ItemReserved",
                Description = "Reserved visible gift",
                Wishlist = wishlist,
                WishlistItem = visibleReservedItem
            });
        context.ItemReservations.AddRange(
            new ItemReservation
            {
                User = actor,
                UserId = actorId,
                WishlistItem = reservedItem,
                IsAnonymous = true
            },
            new ItemReservation
            {
                User = actor,
                UserId = actorId,
                WishlistItem = visibleReservedItem,
                IsAnonymous = false
            });
        await context.SaveChangesAsync();
        return (wishlist.Id, actorId);
    }

    private static TestDbContextFactory CreateFactory() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private sealed class TestDbContextFactory(DbContextOptions<ApplicationDbContext> options)
        : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }
}