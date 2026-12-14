using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenWish.Application.Models.Configuration;
using OpenWish.Application.Services;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Application.Tests.Services;

public class FriendServiceRequestTests
{
    [Fact]
    public async Task SendFriendRequestAsync_RejectsRequestToSelf()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "requester", UserName = "requester" });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendFriendRequestAsync("requester", "requester"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Empty(verificationContext.FriendRequests);
    }

    [Fact]
    public async Task SendFriendRequestAsync_RejectsUnknownReceiver()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "requester", UserName = "requester" });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.SendFriendRequestAsync("requester", "missing"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Empty(verificationContext.FriendRequests);
    }

    [Fact]
    public async Task SendFriendRequestAsync_ThrowsWhenUsersAreAlreadyFriends()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var seedContext = CreateContext(databaseName))
        {
            seedContext.Users.AddRange(
                new ApplicationUser { Id = "requester", UserName = "requester" },
                new ApplicationUser { Id = "receiver", UserName = "receiver" });
            seedContext.Friends.Add(new Friend { UserId = "requester", FriendUserId = "receiver" });
            await seedContext.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendFriendRequestAsync("requester", "receiver"));
    }

    [Fact]
    public async Task SendFriendRequestAsync_ThrowsWhenAPendingRequestAlreadyExists()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var seedContext = CreateContext(databaseName))
        {
            seedContext.Users.AddRange(
                new ApplicationUser { Id = "requester", UserName = "requester" },
                new ApplicationUser { Id = "receiver", UserName = "receiver" });
            seedContext.FriendRequests.Add(new FriendRequest
            {
                RequesterId = "requester",
                ReceiverId = "receiver",
                Status = "Pending"
            });
            await seedContext.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendFriendRequestAsync("requester", "receiver"));
    }

    [Fact]
    public async Task SendFriendRequestAsync_SucceedsForNewRequest()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var seedContext = CreateContext(databaseName))
        {
            seedContext.Users.AddRange(
                new ApplicationUser { Id = "requester", UserName = "requester" },
                new ApplicationUser { Id = "receiver", UserName = "receiver" });
            await seedContext.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);

        var request = await service.SendFriendRequestAsync("requester", "receiver");

        Assert.Equal("requester", request.RequesterId);
        Assert.Equal("receiver", request.ReceiverId);
        Assert.Equal("Pending", request.Status);
    }

    [Fact]
    public async Task SendFriendInviteByEmailAsync_MatchesExistingUserIgnoringEmailCase()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.AddRange(
                new ApplicationUser { Id = "sender", UserName = "sender" },
                new ApplicationUser
                {
                    Id = "receiver",
                    UserName = "receiver",
                    Email = "Receiver@Example.com",
                    NormalizedEmail = "RECEIVER@EXAMPLE.COM"
                });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var emailSender = new NoOpAppEmailSender();
        var service = CreateFriendService(provider, emailSender);

        Assert.True(await service.SendFriendInviteByEmailAsync("sender", "receiver@example.com"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Equal("receiver", (await verificationContext.FriendRequests.SingleAsync()).ReceiverId);
        Assert.Empty(verificationContext.PendingFriendInvites);
        Assert.Equal(0, emailSender.InviteCount);
    }

    [Fact]
    public async Task SendFriendInviteByEmailAsync_RejectsExistingFriendWithoutSendingEmail()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.AddRange(
                new ApplicationUser { Id = "sender", UserName = "sender" },
                new ApplicationUser { Id = "receiver", UserName = "receiver", Email = "receiver@example.com", NormalizedEmail = "RECEIVER@EXAMPLE.COM" });
            context.Friends.Add(new Friend { UserId = "sender", FriendUserId = "receiver" });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var emailSender = new NoOpAppEmailSender();
        var service = CreateFriendService(provider, emailSender);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendFriendInviteByEmailAsync("sender", "receiver@example.com"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Empty(verificationContext.PendingFriendInvites);
        Assert.Empty(verificationContext.FriendRequests);
        Assert.Equal(0, emailSender.InviteCount);
    }

    [Fact]
    public async Task SendFriendInviteByEmailAsync_ClosesObsoleteInviteWhenRecipientHasRegistered()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.AddRange(
                new ApplicationUser { Id = "sender", UserName = "sender" },
                new ApplicationUser { Id = "receiver", UserName = "receiver", Email = "receiver@example.com", NormalizedEmail = "RECEIVER@EXAMPLE.COM" });
            context.PendingFriendInvites.Add(new PendingFriendInvite
            {
                SenderUserId = "sender",
                Email = "Receiver@Example.com"
            });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var emailSender = new NoOpAppEmailSender();
        var service = CreateFriendService(provider, emailSender);

        Assert.True(await service.SendFriendInviteByEmailAsync("sender", "receiver@example.com"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Equal("receiver", (await verificationContext.FriendRequests.SingleAsync()).ReceiverId);
        var invite = await verificationContext.PendingFriendInvites.SingleAsync();
        Assert.Equal("Cancelled", invite.Status);
        Assert.True(invite.Deleted);
        Assert.Empty(await service.GetPendingFriendInvitesAsync("sender"));
        Assert.Equal(0, emailSender.InviteCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendFriendInviteByEmailAsync_ClosesStaleInviteWhenRelationshipExists(bool alreadyFriends)
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.AddRange(
                new ApplicationUser { Id = "sender", UserName = "sender" },
                new ApplicationUser { Id = "receiver", UserName = "receiver", Email = "receiver@example.com", NormalizedEmail = "RECEIVER@EXAMPLE.COM" });
            context.PendingFriendInvites.Add(new PendingFriendInvite
            {
                SenderUserId = "sender",
                Email = "Receiver@Example.com"
            });
            if (alreadyFriends)
            {
                context.Friends.Add(new Friend { UserId = "receiver", FriendUserId = "sender" });
            }
            else
            {
                context.FriendRequests.Add(new FriendRequest
                {
                    RequesterId = "receiver",
                    ReceiverId = "sender",
                    Status = "Pending"
                });
            }
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var emailSender = new NoOpAppEmailSender();
        var service = CreateFriendService(provider, emailSender);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendFriendInviteByEmailAsync("sender", "receiver@example.com"));

        await using var verificationContext = CreateContext(databaseName);
        var invite = await verificationContext.PendingFriendInvites.SingleAsync();
        Assert.Equal("Cancelled", invite.Status);
        Assert.True(invite.Deleted);
        Assert.Empty(await service.GetPendingFriendInvitesAsync("sender"));
        Assert.Equal(0, emailSender.InviteCount);
        Assert.Equal(alreadyFriends ? 0 : 1, await verificationContext.FriendRequests.CountAsync());
    }

    [Fact]
    public async Task SendFriendInviteByEmailAsync_ConcurrentPostgresRequestsDeliverOnce()
    {
        var connectionString = Environment.GetEnvironmentVariable("OPENWISH_TEST_POSTGRES");
        if (connectionString is null)
        {
            return;
        }

        var senderId = $"invite-test-{Guid.NewGuid():N}";
        var email = $"{senderId}@openwish.local";
        await using (var context = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options))
        {
            context.Users.Add(new ApplicationUser { Id = senderId, UserName = senderId });
            await context.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(connectionString));
        using var provider = services.BuildServiceProvider();
        var emailSender = new NoOpAppEmailSender { InviteDelay = TimeSpan.FromMilliseconds(250) };
        var service = CreateFriendService(provider, emailSender);

        var outcomes = await Task.WhenAll(
            service.SendFriendInviteByEmailAsync(senderId, email),
            service.SendFriendInviteByEmailAsync(senderId, email));

        Assert.All(outcomes, Assert.True);
        Assert.Equal(1, emailSender.InviteCount);
        await using var verificationContext = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options);
        Assert.Equal(1, await verificationContext.PendingFriendInvites.CountAsync(
            invite => invite.SenderUserId == senderId && invite.Email == email &&
                invite.Status == "Pending" && !invite.Deleted));
    }

    [Fact]
    public async Task SendFriendInviteByEmailAsync_DoesNotRecordInviteWhenDeliveryFails()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "sender", UserName = "sender" });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider, new NoOpAppEmailSender { FailInvites = true });

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.SendFriendInviteByEmailAsync("sender", "receiver@example.com"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Empty(verificationContext.PendingFriendInvites);
    }

    [Fact]
    public async Task SendFriendInvitesByEmailAsync_HandlesNullEntriesAndContinuesWithValidAddresses()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "sender", UserName = "sender" });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var emailSender = new NoOpAppEmailSender();
        var service = CreateFriendService(provider, emailSender);

        var succeeded = await service.SendFriendInvitesByEmailAsync(
            "sender", [" Valid@Example.com ", null!, "valid@example.com", "next@example.com"]);

        Assert.False(succeeded);
        await using var verificationContext = CreateContext(databaseName);
        Assert.Equal(2, await verificationContext.PendingFriendInvites.CountAsync());
        Assert.Equal(2, emailSender.InviteCount);
    }

    [Fact]
    public async Task SendFriendInvitesByEmailAsync_RejectsMoreThanTwentyAddresses()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "sender", UserName = "sender" });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var emailSender = new NoOpAppEmailSender();
        var service = CreateFriendService(provider, emailSender);

        await Assert.ThrowsAsync<ArgumentException>(() => service.SendFriendInvitesByEmailAsync(
            "sender", Enumerable.Range(0, 21).Select(i => $"friend{i}@example.com")));

        Assert.Equal(0, emailSender.InviteCount);
    }

    [Fact]
    public async Task SendFriendInvitesByEmailAsync_PropagatesDeliveryFailures()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "sender", UserName = "sender" });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider, new NoOpAppEmailSender { FailInvites = true });

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.SendFriendInvitesByEmailAsync("sender", ["first@example.com", "second@example.com"]));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Empty(verificationContext.PendingFriendInvites);
    }

    [Fact]
    public async Task SendFriendInviteByEmailAsync_ReusesPendingInviteIgnoringEmailCase()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "sender", UserName = "sender" });
            context.PendingFriendInvites.Add(new PendingFriendInvite
            {
                SenderUserId = "sender",
                Email = "Receiver@Example.com"
            });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var emailSender = new NoOpAppEmailSender();
        var service = CreateFriendService(provider, emailSender);

        Assert.True(await service.SendFriendInviteByEmailAsync("sender", "receiver@example.com"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Single(await verificationContext.PendingFriendInvites.ToListAsync());
        Assert.Equal(1, emailSender.InviteCount);
    }

    [Fact]
    public async Task SendFriendInviteByEmailAsync_TrimsAddressBeforeSavingAndSending()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "sender", UserName = "sender" });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var emailSender = new NoOpAppEmailSender();
        var service = CreateFriendService(provider, emailSender);

        Assert.True(await service.SendFriendInviteByEmailAsync("sender", "  receiver@example.com  "));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Equal("receiver@example.com", (await verificationContext.PendingFriendInvites.SingleAsync()).Email);
        Assert.Equal("receiver@example.com", emailSender.LastInviteAddress);
        Assert.Contains("receiver%40example.com", emailSender.LastInviteLink);
    }

    [Theory]
    [InlineData("Accepted")]
    [InlineData("Cancelled")]
    public async Task CancelPendingFriendInviteAsync_DoesNotChangeCompletedInvite(string status)
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "sender", UserName = "sender" });
            context.PendingFriendInvites.Add(new PendingFriendInvite
            {
                SenderUserId = "sender",
                Email = "receiver@example.com",
                Status = status
            });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);
        await using var verificationContext = CreateContext(databaseName);
        var inviteId = (await verificationContext.PendingFriendInvites.SingleAsync()).Id;

        Assert.False(await service.CancelPendingFriendInviteAsync(inviteId, "sender"));
        var invite = await verificationContext.PendingFriendInvites.SingleAsync();
        Assert.Equal(status, invite.Status);
        Assert.False(invite.Deleted);
    }

    [Fact]
    public async Task CreateFriendshipFromInviteAsync_ConsumesInviteWhenAlreadyFriends()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.AddRange(
                new ApplicationUser { Id = "sender", UserName = "sender" },
                new ApplicationUser { Id = "new-user", UserName = "new-user", Email = "Receiver@Example.com" });
            context.Friends.Add(new Friend { UserId = "sender", FriendUserId = "new-user" });
            context.PendingFriendInvites.Add(new PendingFriendInvite
            {
                SenderUserId = "sender",
                Email = "receiver@example.com"
            });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);

        Assert.True(await service.CreateFriendshipFromInviteAsync("new-user", "sender"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Equal("Accepted", (await verificationContext.PendingFriendInvites.SingleAsync()).Status);
        Assert.Single(await verificationContext.Friends.ToListAsync());
    }

    [Fact]
    public async Task CreateFriendshipFromInviteAsync_SavesFriendshipBeforeNotifying()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var context = CreateContext(databaseName))
        {
            context.Users.AddRange(
                new ApplicationUser { Id = "sender", UserName = "sender" },
                new ApplicationUser { Id = "new-user", UserName = "new-user", Email = "receiver@example.com" });
            context.PendingFriendInvites.Add(new PendingFriendInvite
            {
                SenderUserId = "sender",
                Email = "receiver@example.com"
            });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider, notificationService: new NoOpNotificationService(failAcceptance: true));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.CreateFriendshipFromInviteAsync("new-user", "sender"));

        await using var verificationContext = CreateContext(databaseName);
        Assert.Equal("Accepted", (await verificationContext.PendingFriendInvites.SingleAsync()).Status);
        Assert.Equal(2, await verificationContext.Friends.CountAsync(f => !f.Deleted));
    }

    [Fact]
    public async Task ResendPendingFriendInviteAsync_DoesNotAdvanceDateWhenDeliveryFails()
    {
        var databaseName = Guid.NewGuid().ToString();
        var originalDate = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await using (var context = CreateContext(databaseName))
        {
            context.Users.Add(new ApplicationUser { Id = "sender", UserName = "sender" });
            context.PendingFriendInvites.Add(new PendingFriendInvite
            {
                SenderUserId = "sender",
                Email = "receiver@example.com",
                InviteDate = originalDate,
                UpdatedOn = originalDate
            });
            await context.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider, new NoOpAppEmailSender { FailInvites = true });
        await using var verificationContext = CreateContext(databaseName);
        var inviteId = (await verificationContext.PendingFriendInvites.SingleAsync()).Id;

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.ResendPendingFriendInviteAsync(inviteId, "sender"));

        var invite = await verificationContext.PendingFriendInvites.SingleAsync();
        Assert.Equal(originalDate, invite.InviteDate);
        Assert.Equal(originalDate, invite.UpdatedOn);
    }

    [Fact]
    public async Task GetFriendSuggestionsAsync_SuggestsOnlyCoParticipantsAndCollaboratorsWhoAreNotConnected()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var seed = CreateContext(databaseName))
        {
            var me = new ApplicationUser { Id = "me", UserName = "me", Email = "me@example.com" };
            var friend = new ApplicationUser { Id = "friend", UserName = "friend", Email = "friend@example.com" };
            var mate = new ApplicationUser { Id = "mate", UserName = "mate@example.com", Email = "mate@example.com" };
            var host = new ApplicationUser { Id = "host", UserName = "host", Email = "host@example.com" };
            var pending = new ApplicationUser { Id = "pending", UserName = "pending" };
            var collaborator = new ApplicationUser { Id = "collab", UserName = "collab" };
            var stranger = new ApplicationUser { Id = "stranger", UserName = "stranger" };
            var removed = new ApplicationUser { Id = "removed", UserName = "removed" };
            seed.Users.AddRange(me, friend, mate, host, pending, collaborator, stranger, removed);

            var evt = new Event { Name = "Holiday", CreatedBy = host, Date = DateTimeOffset.UtcNow.AddDays(10) };
            evt.EventUsers.Add(new EventUser { User = me, Status = "Accepted", IsAccepted = true });
            evt.EventUsers.Add(new EventUser { User = friend, Status = "Accepted", IsAccepted = true });
            evt.EventUsers.Add(new EventUser { User = mate, Status = "Accepted", IsAccepted = true });
            evt.EventUsers.Add(new EventUser { User = pending, Status = "Accepted", IsAccepted = true });
            evt.EventUsers.Add(new EventUser { User = removed, Status = "Accepted", IsAccepted = true, Deleted = true });
            seed.Events.Add(evt);

            var wishlist = new Wishlist { Name = "Garden", Owner = me, OwnerId = "me" };
            seed.Wishlists.Add(wishlist);
            seed.WishlistPermissions.Add(new WishlistPermission { Wishlist = wishlist, User = collaborator, PermissionType = "Edit" });

            seed.Friends.Add(new Friend { UserId = "me", FriendUserId = "friend" });
            seed.Friends.Add(new Friend { UserId = "friend", FriendUserId = "me" });
            seed.FriendRequests.Add(new FriendRequest { RequesterId = "pending", ReceiverId = "me", Status = "Pending" });
            await seed.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);

        var suggestions = (await service.GetFriendSuggestionsAsync("me")).ToList();

        Assert.Equal(["collab", "host", "mate"], suggestions.Select(s => s.UserId).ToArray());
        Assert.Equal("Both in Holiday", suggestions.Single(s => s.UserId == "mate").Reason);
        Assert.Equal("OpenWish member", suggestions.Single(s => s.UserId == "mate").UserName);
        Assert.DoesNotContain(suggestions, s => s.UserName.Contains('@'));
        Assert.Equal("Shares Garden", suggestions.Single(s => s.UserId == "collab").Reason);
        Assert.DoesNotContain(suggestions, s => s.UserId is "stranger" or "friend" or "pending" or "removed" or "me");
        Assert.Single(await service.GetFriendSuggestionsAsync("me", 1));
        Assert.Empty(await service.GetFriendSuggestionsAsync("stranger"));
    }

    [Fact]
    public async Task FriendRequestPublicIdOverloads_OnlyLetTheReceiverAccept()
    {
        var databaseName = Guid.NewGuid().ToString();
        await using (var seedContext = CreateContext(databaseName))
        {
            seedContext.Users.AddRange(
                new ApplicationUser { Id = "requester", UserName = "requester" },
                new ApplicationUser { Id = "receiver", UserName = "receiver" });
            await seedContext.SaveChangesAsync();
        }

        using var provider = BuildServiceProvider(databaseName);
        var service = CreateFriendService(provider);
        var request = await service.SendFriendRequestAsync("requester", "receiver");

        Assert.False(await service.AcceptFriendRequestByPublicIdAsync("missing", "receiver"));
        Assert.False(await service.AcceptFriendRequestByPublicIdAsync(request.PublicId, "requester"));
        Assert.True(await service.AcceptFriendRequestByPublicIdAsync(request.PublicId, "receiver"));
        Assert.True(await service.AreFriendsAsync("requester", "receiver"));
    }

    private static ApplicationDbContext CreateContext(string databaseName) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options);

    private static ServiceProvider BuildServiceProvider(string databaseName)
    {
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName));
        return services.BuildServiceProvider();
    }

    private static FriendService CreateFriendService(
        ServiceProvider provider,
        IAppEmailSender? emailSender = null,
        INotificationService? notificationService = null)
    {
        var options = Options.Create(new OpenWishSettings { BaseUri = "https://openwish.local" });

        return new FriendService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            notificationService ?? new NoOpNotificationService(),
            emailSender ?? new NoOpAppEmailSender(),
            options,
            NullLogger<FriendService>.Instance);
    }

    private sealed class NoOpNotificationService(bool failAcceptance = false) : INotificationService
    {
        public Task<NotificationModel> CreateNotificationAsync(string userId, string message, NotificationText? text = null) =>
            Task.FromResult(new NotificationModel());

        public Task<NotificationModel> CreateNotificationAsync(
            string senderUserId,
            string targetUserId,
            string title,
            string message,
            string type,
            NotificationActionModel? action = null, NotificationText? text = null) =>
            failAcceptance && title == "Friend Invitation Accepted"
                ? Task.FromException<NotificationModel>(new HttpRequestException("Notification unavailable"))
                : Task.FromResult(new NotificationModel());

        public Task<bool> DeleteNotificationAsync(string notificationPublicId, string userId) =>
            Task.FromResult(true);

        public Task<int> GetUnreadNotificationCountAsync(string userId) => Task.FromResult(0);

        public Task<IEnumerable<NotificationModel>> GetUserNotificationsAsync(string userId, bool includeRead = false) =>
            Task.FromResult<IEnumerable<NotificationModel>>([]);

        public Task<bool> MarkAllNotificationsAsReadAsync(string userId) => Task.FromResult(true);

        public Task<bool> MarkNotificationAsReadAsync(string notificationPublicId, string userId) =>
            Task.FromResult(true);
    }

    private sealed class NoOpAppEmailSender : IAppEmailSender
    {
        public bool FailInvites { get; init; }
        public TimeSpan InviteDelay { get; init; }
        private int _inviteCount;
        public int InviteCount => Volatile.Read(ref _inviteCount);
        public string? LastInviteAddress { get; private set; }
        public string? LastInviteLink { get; private set; }

        public Task SendConfirmationLinkAsync(string toEmail, string confirmationLink) => Task.CompletedTask;
        public Task SendPasswordResetCodeAsync(string toEmail, string resetCode) => Task.CompletedTask;
        public Task SendPasswordResetLinkAsync(string toEmail, string resetLink) => Task.CompletedTask;
        public async Task SendFriendInviteEmailAsync(string toEmail, string inviterName, string inviteLink)
        {
            if (FailInvites)
            {
                throw new HttpRequestException("Email unavailable");
            }
            if (InviteDelay != TimeSpan.Zero)
            {
                await Task.Delay(InviteDelay);
            }
            Interlocked.Increment(ref _inviteCount);
            LastInviteAddress = toEmail;
            LastInviteLink = inviteLink;
        }
        public Task SendEventInviteEmailAsync(string toEmail, string inviterName, string eventName, string inviteLink) => Task.CompletedTask;
        public Task SendGiftExchangeDrawnEmailAsync(string toEmail, string eventName, string? recipientName, string eventLink) => Task.CompletedTask;
        public Task SendGuestEventAccessEmailAsync(string toEmail, string eventName, string accessLink, bool matchReady = false,
            string? accountLink = null, string? inviterName = null) => Task.CompletedTask;
        public Task SendGiftExchangeResetEmailAsync(string toEmail, string eventName, string eventLink) => Task.CompletedTask;
        public Task SendEmailAsync(string toEmail, string subject, string message) => Task.CompletedTask;
        public Task SendRegistrationNeedsInvitationAsync(string toEmail, string signInLink) => Task.CompletedTask;
        public Task<bool> SendOperatorTestEmailAsync(string toEmail, string? serverAddress) => Task.FromResult(true);
    }
}