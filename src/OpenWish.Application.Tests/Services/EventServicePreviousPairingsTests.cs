using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenWish.Application.Models.Configuration;
using OpenWish.Application.Services;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Application.Tests.Services;

public class EventServicePreviousPairingsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Draw_OnlyNamesRecipientsInMessagesWhenGiftBoxRevealIsOff(bool useGiftBoxReveal)
    {
        var (events, exchange, database, recorder) = await CreateServiceAsync(people: 2, avoid: false);
        await using (var context = Open(database))
        {
            var evt = await context.Events.SingleAsync(e => e.PublicId == "next");
            evt.UseGiftBoxReveal = useGiftBoxReveal;
            await context.SaveChangesAsync();
        }

        await exchange.DrawNamesByPublicIdAsync("next", "u0");

        Assert.Equal(2, recorder.DrawnEmails.Count);
        Assert.Equal(2, recorder.DrawnNotifications.Count);
        Assert.All(recorder.DrawnEmails, email =>
        {
            Assert.Equal("https://openwish.local/events/next", email.Link);
            if (useGiftBoxReveal)
            {
                Assert.Null(email.RecipientName);
            }
            else
            {
                Assert.Contains(email.RecipientName, new[] { "u0", "u1" });
            }
        });
        Assert.All(recorder.DrawnNotifications, notification =>
        {
            if (useGiftBoxReveal)
            {
                Assert.Equal("Your gift exchange match is ready", notification.Title);
                Assert.Contains("Open your gift", notification.Message);
                Assert.DoesNotContain("u0", notification.Message);
                Assert.DoesNotContain("u1", notification.Message);
            }
            else
            {
                Assert.Equal("Gift Exchange Names Drawn!", notification.Title);
                Assert.Contains(" is u", notification.Message);
            }
        });
    }

    [Fact]
    public async Task Draw_AvoidsThePastExchangePairings()
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var (_, exchange, database, _) = await CreateServiceAsync(people: 3, avoid: true);

            await exchange.DrawNamesByPublicIdAsync("next", "u0");

            await using var verify = Open(database);
            var drawn = await verify.GiftExchanges.Where(g => g.Event!.PublicId == "next").ToListAsync();
            Assert.Equal(3, drawn.Count);
            Assert.DoesNotContain(drawn, g => PreviousReceiver(g.GiverId!) == g.ReceiverId);
        }
    }

    [Fact]
    public async Task Draw_RefusesToRepeatPastMatchesWhenTheGroupCannotAvoidThem()
    {
        var (_, exchange, database, _) = await CreateServiceAsync(people: 2, avoid: true);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.DrawNamesByPublicIdAsync("next", "u0"));

        Assert.Contains("Allow repeat matches", error.Message);
        await using var verify = Open(database);
        Assert.Equal(0, await verify.GiftExchanges.CountAsync(g => g.Event!.PublicId == "next"));
    }

    [Fact]
    public async Task Draw_RefusesWhenTheChosenPastExchangeWasReset()
    {
        var (_, exchange, database, _) = await CreateServiceAsync(people: 3, avoid: true);
        await exchange.ResetGiftExchangeByPublicIdAsync("previous", "u0");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.DrawNamesByPublicIdAsync("next", "u0"));

        Assert.Contains("reset or deleted", error.Message);
        await using var verify = Open(database);
        Assert.Equal(0, await verify.GiftExchanges.CountAsync(g => g.Event!.PublicId == "next" && !g.Deleted));
    }

    [Fact]
    public async Task PastExchangeOptionsIncludeEveryDrawnExchange()
    {
        var (_, exchange, database, _) = await CreateServiceAsync(people: 3, avoid: false);
        await using (var seed = Open(database))
        {
            var organizer = await seed.Users.SingleAsync(u => u.Id == "u0");
            seed.Events.AddRange(Enumerable.Range(0, 25).Select(i => new Event
            {
                PublicId = $"old-{i}",
                Name = $"Exchange {i}",
                CreatedBy = organizer,
                Date = DateTimeOffset.UtcNow.AddYears(-i - 2),
                IsGiftExchange = true,
                NamesDrawnOn = DateTimeOffset.UtcNow.AddYears(-i - 2)
            }));
            await seed.SaveChangesAsync();
        }

        var options = await exchange.GetPastExchangeOptionsByPublicIdAsync("next", "u0");

        Assert.Equal(26, options.Count);
        Assert.Contains(options, o => o.PublicId == "old-24");
    }

    [Fact]
    public async Task OrganizerCanChooseAndClearThePastExchangeToAvoid()
    {
        var (events, exchange, _, _) = await CreateServiceAsync(people: 3, avoid: false);

        var options = await exchange.GetPastExchangeOptionsByPublicIdAsync("next", "u0");
        Assert.Equal("previous", Assert.Single(options).PublicId);

        var saved = await exchange.SetAvoidedPastExchangeByPublicIdAsync("next", "previous", "u0");
        Assert.Equal("Last year", saved!.Name);
        var model = await events.GetEventByPublicIdAsync("next", "u0");
        Assert.True(model.AvoidsPreviousPairings);
        Assert.Equal("previous", model.AvoidPairingsFromEventPublicId);

        Assert.Null(await exchange.SetAvoidedPastExchangeByPublicIdAsync("next", null, "u0"));
        Assert.False((await events.GetEventByPublicIdAsync("next", "u0")).AvoidsPreviousPairings);
    }

    [Fact]
    public async Task PastMatchesAreOrganizerOnlyAndLockedAfterTheDraw()
    {
        var (_, exchange, _, _) = await CreateServiceAsync(people: 3, avoid: false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => exchange.GetPastExchangeOptionsByPublicIdAsync("next", "u1"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => exchange.SetAvoidedPastExchangeByPublicIdAsync("next", "previous", "u1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.SetAvoidedPastExchangeByPublicIdAsync("next", "next", "u0"));

        await exchange.DrawNamesByPublicIdAsync("next", "u0");
        await Assert.ThrowsAsync<InvalidOperationException>(() => exchange.SetAvoidedPastExchangeByPublicIdAsync("next", "previous", "u0"));
    }

    [Fact]
    public async Task Draw_WithoutAPastExchangeIgnoresHistory()
    {
        var (_, exchange, database, _) = await CreateServiceAsync(people: 2, avoid: false);

        await exchange.DrawNamesByPublicIdAsync("next", "u0");

        await using var verify = Open(database);
        Assert.Equal(2, await verify.GiftExchanges.CountAsync(g => g.Event!.PublicId == "next"));
    }

    [Fact]
    public async Task OrganizerSeesThatPairingsAreAvoided_ButMembersDoNot()
    {
        var (events, _, _, _) = await CreateServiceAsync(people: 3, avoid: true);

        Assert.True((await events.GetEventByPublicIdAsync("next", "u0")).AvoidsPreviousPairings);
        Assert.False((await events.GetEventByPublicIdAsync("next", "u1")).AvoidsPreviousPairings);
    }

    private static string PreviousReceiver(string giverId) => giverId switch
    {
        "u0" => "u1",
        "u1" => "u2",
        _ => "u0"
    };

    private static ApplicationDbContext Open(string database) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(database).Options);

    private static async Task<(EventService Events, GiftExchangeService GiftExchange, string Database, InviteRecorder Invites)> CreateServiceAsync(int people, bool avoid)
    {
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName));
        var provider = services.BuildServiceProvider();

        await using (var seed = provider.GetRequiredService<ApplicationDbContext>())
        {
            var users = Enumerable.Range(0, people)
                .Select(i => new ApplicationUser { Id = $"u{i}", UserName = $"u{i}", Email = $"u{i}@example.com" })
                .ToList();
            seed.Users.AddRange(users);

            var previous = new Event { PublicId = "previous", Name = "Last year", CreatedBy = users[0], Date = DateTimeOffset.UtcNow.AddDays(-300), IsGiftExchange = true, NamesDrawnOn = DateTimeOffset.UtcNow.AddDays(-310) };
            for (var i = 0; i < people; i++)
            {
                var receiver = users[(i + 1) % people];
                previous.GiftExchanges.Add(new GiftExchange { Giver = users[i], GiverId = users[i].Id, Receiver = receiver, ReceiverId = receiver.Id, ReceiverPreferences = string.Empty });
            }

            var next = new Event { PublicId = "next", Name = "This year", CreatedBy = users[0], Date = DateTimeOffset.UtcNow.AddDays(30), IsGiftExchange = true, AvoidPairingsFromEvent = avoid ? previous : null };
            foreach (var user in users.Skip(1))
            {
                next.EventUsers.Add(new EventUser { User = user, Status = "Accepted", IsAccepted = true });
            }

            seed.Events.AddRange(previous, next);
            await seed.SaveChangesAsync();
        }

        var invites = new InviteRecorder();
        var events = new EventService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Recorder<INotificationService>.Create(invites),
            Recorder<IAppEmailSender>.Create(invites),
            Options.Create(new OpenWishSettings { BaseUri = "https://openwish.local" }),
            NullLogger<EventService>.Instance);
        var exchange = new GiftExchangeService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Recorder<INotificationService>.Create(invites),
            Recorder<IAppEmailSender>.Create(invites),
            Options.Create(new OpenWishSettings { BaseUri = "https://openwish.local" }),
            NullLogger<GiftExchangeService>.Instance);
        return (events, exchange, databaseName, invites);
    }

    private sealed class InviteRecorder
    {
        public List<string> Emails { get; } = [];
        public int Notifications { get; set; }
        public List<(string? RecipientName, string Link)> DrawnEmails { get; } = [];
        public List<(string Title, string Message)> DrawnNotifications { get; } = [];
    }

    private class Recorder<T> : DispatchProxy where T : class
    {
        private InviteRecorder _recorder = new();

        public static T Create(InviteRecorder recorder)
        {
            var proxy = Create<T, Recorder<T>>();
            ((Recorder<T>)(object)proxy)._recorder = recorder;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "SendEventInviteEmailAsync")
            {
                _recorder.Emails.Add((string)args![0]!);
            }
            else if (targetMethod.Name == "CreateNotificationAsync")
            {
                _recorder.Notifications++;
                _recorder.DrawnNotifications.Add(((string)args![2]!, (string)args[3]!));
            }
            else if (targetMethod.Name == "SendGiftExchangeDrawnEmailAsync")
            {
                _recorder.DrawnEmails.Add(((string?)args![2], (string)args[3]!));
            }

            var returnType = targetMethod.ReturnType;
            if (returnType == typeof(Task))
            {
                return Task.CompletedTask;
            }

            var resultType = returnType.GetGenericArguments()[0];
            var value = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null, [value]);
        }
    }
}