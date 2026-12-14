using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenWish.Application.Models.Configuration;
using OpenWish.Application.Services;
using OpenWish.Data;
using OpenWish.Data.Entities;
using Xunit;

namespace OpenWish.Application.Tests.Services;

public class EventServiceRevealTests
{
    [Fact]
    public async Task Reveal_RequiresTheOrganizer()
    {
        var (_, exchange, _) = await CreateServiceAsync(daysFromNow: -2);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            exchange.RevealGiftExchangeByPublicIdAsync("event", "member"));
    }

    [Fact]
    public async Task Reveal_WaitsForTheEventDate()
    {
        var (_, exchange, _) = await CreateServiceAsync(daysFromNow: 3);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            exchange.RevealGiftExchangeByPublicIdAsync("event", "host"));
    }

    [Fact]
    public async Task Reveal_RequiresDrawnNames()
    {
        var (_, exchange, _) = await CreateServiceAsync(daysFromNow: -2, drawn: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            exchange.RevealGiftExchangeByPublicIdAsync("event", "host"));
    }

    [Fact]
    public async Task Reveal_SharesNamesOnlyWithMembersAfterTheOrganizerReveals()
    {
        var (_, exchange, _) = await CreateServiceAsync(daysFromNow: -2);

        Assert.Empty(await exchange.GetRevealedPairingsByPublicIdAsync("event", "member"));

        var revealed = await exchange.RevealGiftExchangeByPublicIdAsync("event", "host");
        var firstRevealTime = revealed.AssignmentsRevealedOn;
        Assert.NotNull(firstRevealTime);
        Assert.Equal(firstRevealTime, (await exchange.RevealGiftExchangeByPublicIdAsync("event", "host")).AssignmentsRevealedOn);

        var pairings = (await exchange.GetRevealedPairingsByPublicIdAsync("event", "member")).ToList();
        Assert.Equal(2, pairings.Count);
        Assert.Contains(pairings, p => p.GiverName == "host" && p.ReceiverName == "member");
        Assert.Contains(pairings, p => p.GiverName == "member" && p.ReceiverName == "host");
        Assert.DoesNotContain(pairings, p => p.GiverName.Contains('@') || p.ReceiverName.Contains('@'));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            exchange.GetRevealedPairingsByPublicIdAsync("event", "outsider"));
    }

    [Fact]
    public async Task Reset_IsBlockedOnceRevealed()
    {
        var (_, exchange, _) = await CreateServiceAsync(daysFromNow: -2);
        await exchange.RevealGiftExchangeByPublicIdAsync("event", "host");

        await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.ResetGiftExchangeByPublicIdAsync("event", "host"));
    }

    [Fact]
    public async Task Reveal_NeverSharesEmailValuedUsernames()
    {
        var (_, exchange, _) = await CreateServiceAsync(daysFromNow: -2, memberUserName: "member@example.com");
        await exchange.RevealGiftExchangeByPublicIdAsync("event", "host");

        var pairings = (await exchange.GetRevealedPairingsByPublicIdAsync("event", "host")).ToList();

        Assert.DoesNotContain(pairings, p => p.GiverName.Contains('@') || p.ReceiverName.Contains('@'));
        Assert.Contains(pairings, p => p.GiverName == "member" && p.ReceiverName == "host");
    }

    [Fact]
    public async Task Reveal_PreservesTheParticipantChosenName()
    {
        var (_, exchange, _) = await CreateServiceAsync(
            daysFromNow: -2,
            memberUserName: "member@example.com",
            memberGuestDisplayName: "Summer guest");
        await exchange.RevealGiftExchangeByPublicIdAsync("event", "host");

        var pairings = (await exchange.GetRevealedPairingsByPublicIdAsync("event", "host")).ToList();

        Assert.Contains(pairings, p => p.GiverName == "Summer guest" && p.ReceiverName == "host");
        Assert.DoesNotContain(pairings, p => p.GiverName.Contains('@') || p.ReceiverName.Contains('@'));
    }

    [Fact]
    public async Task Draw_IsBlockedOnceRevealedEvenIfTheDrawDateIsCleared()
    {
        var (events, exchange, _) = await CreateServiceAsync(daysFromNow: -2);
        await exchange.RevealGiftExchangeByPublicIdAsync("event", "host");
        var model = await events.GetEventByPublicIdAsync("event", "host");
        model.NamesDrawnOn = null;

        await events.UpdateEventByPublicIdAsync("event", model, "host");

        Assert.NotNull((await events.GetEventByPublicIdAsync("event", "host")).NamesDrawnOn);
        await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.DrawNamesByPublicIdAsync("event", "host"));
    }

    private static async Task<(EventService Events, GiftExchangeService GiftExchange, string Database)> CreateServiceAsync(
        int daysFromNow,
        bool drawn = true,
        string memberUserName = "member",
        string? memberGuestDisplayName = null)
    {
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName));
        var provider = services.BuildServiceProvider();

        await using (var seed = provider.GetRequiredService<ApplicationDbContext>())
        {
            var host = new ApplicationUser { Id = "host", UserName = "host", Email = "host@example.com" };
            var member = new ApplicationUser { Id = "member", UserName = memberUserName, Email = "member@example.com" };
            seed.Users.AddRange(host, member, new ApplicationUser { Id = "outsider", UserName = "outsider" });
            var evt = new Event
            {
                PublicId = "event",
                Name = "Exchange",
                CreatedBy = host,
                Date = DateTimeOffset.UtcNow.AddDays(daysFromNow),
                IsGiftExchange = true,
                NamesDrawnOn = drawn ? DateTimeOffset.UtcNow.AddDays(-20) : null
            };
            var memberParticipant = new EventUser
            {
                User = member,
                UserId = member.Id,
                GuestDisplayName = memberGuestDisplayName,
                Status = "Accepted",
                IsAccepted = true
            };
            evt.EventUsers.Add(memberParticipant);
            if (drawn)
            {
                evt.GiftExchanges.Add(new GiftExchange
                {
                    Giver = host,
                    Receiver = member,
                    GiverId = "host",
                    ReceiverId = "member",
                    ReceiverParticipant = memberParticipant,
                    ReceiverPreferences = string.Empty
                });
                evt.GiftExchanges.Add(new GiftExchange
                {
                    Giver = member,
                    Receiver = host,
                    GiverId = "member",
                    ReceiverId = "host",
                    GiverParticipant = memberParticipant,
                    ReceiverPreferences = string.Empty
                });
            }

            seed.Events.Add(evt);
            await seed.SaveChangesAsync();
        }

        var events = new EventService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            null!,
            null!,
            Options.Create(new OpenWishSettings { BaseUri = "https://openwish.local" }),
            NullLogger<EventService>.Instance);
        var exchange = new GiftExchangeService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            null!,
            null!,
            Options.Create(new OpenWishSettings { BaseUri = "https://openwish.local" }),
            NullLogger<GiftExchangeService>.Instance);
        return (events, exchange, databaseName);
    }
}