using Microsoft.EntityFrameworkCore;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using Xunit;

namespace OpenWish.Application.Tests.Services.Administration;

public class RegistrationPolicyServiceTests
{
    [Fact]
    public async Task ExistingServersStayOpenUntilAnAdministratorChoosesOtherwise()
    {
        var test = new AdministrationTestContext();
        await test.AddUserAsync("member", "member@example.test");
        var policy = test.Registration();

        var availability = await policy.GetAvailabilityAsync();
        Assert.Equal(RegistrationMode.Open, availability.Mode);
        Assert.False(availability.IsFirstRun);
        Assert.True(availability.AcceptsNewAccounts);
        Assert.True(await policy.CanRegisterAsync("anyone@example.test"));
    }

    [Theory]
    [InlineData("Closed", RegistrationMode.Closed)]
    [InlineData("inviteonly", RegistrationMode.InviteOnly)]
    [InlineData("Unknown", RegistrationMode.Open)]
    [InlineData("", RegistrationMode.Open)]
    public async Task StoredModesAreReadTolerantly(string stored, RegistrationMode expected)
    {
        var test = new AdministrationTestContext();
        await test.AddUserAsync("member", "member@example.test");
        await SetModeAsync(test, stored);

        Assert.Equal(expected, (await test.Registration().GetAvailabilityAsync()).Mode);
    }

    [Fact]
    public async Task ClosedRegistrationRefusesEveryoneExceptTheFirstAccount()
    {
        var test = new AdministrationTestContext();
        await SetModeAsync(test, "Closed");
        var policy = test.Registration();

        // A brand-new server always lets its operator create the first account.
        var firstRun = await policy.GetAvailabilityAsync();
        Assert.True(firstRun.IsFirstRun);
        Assert.True(firstRun.AcceptsNewAccounts);
        Assert.Equal(RegistrationMode.Open, firstRun.EffectiveMode);
        Assert.True(await policy.CanRegisterAsync("operator@example.test"));

        await test.AddUserAsync("operator", "operator@example.test");
        await AddFriendInviteAsync(test, "invited@example.test", "Pending");

        var closed = await policy.GetAvailabilityAsync();
        Assert.False(closed.AcceptsNewAccounts);
        Assert.False(await policy.CanRegisterAsync("someone@example.test"));
        Assert.False(await policy.CanRegisterAsync("invited@example.test"));
    }

    [Fact]
    public async Task InviteOnlyAcceptsPendingFriendInvitationsWhateverTheCase()
    {
        var test = new AdministrationTestContext();
        await test.AddUserAsync("member", "member@example.test");
        await SetModeAsync(test, "InviteOnly");
        await AddFriendInviteAsync(test, "Pending.Friend@Example.test", "Pending");
        await AddFriendInviteAsync(test, "cancelled@example.test", "Cancelled");
        await AddFriendInviteAsync(test, "accepted@example.test", "Accepted");
        await AddFriendInviteAsync(test, "deleted@example.test", "Pending", deleted: true);
        var policy = test.Registration();

        Assert.True((await policy.GetAvailabilityAsync()).AcceptsNewAccounts);
        Assert.True(await policy.CanRegisterAsync(" pending.friend@EXAMPLE.test "));
        Assert.False(await policy.CanRegisterAsync("cancelled@example.test"));
        Assert.False(await policy.CanRegisterAsync("accepted@example.test"));
        Assert.False(await policy.CanRegisterAsync("deleted@example.test"));
        Assert.False(await policy.CanRegisterAsync("stranger@example.test"));
        Assert.False(await policy.CanRegisterAsync(""));
    }

    [Fact]
    public async Task InviteOnlyAcceptsOpenEventInvitationsIncludingGuestsWhoAlreadyJoined()
    {
        var test = new AdministrationTestContext();
        await test.AddUserAsync("organizer", "organizer@example.test");
        await SetModeAsync(test, "InviteOnly");
        await using (var context = test.CreateDbContext())
        {
            var organizer = await context.Users.SingleAsync(user => user.Id == "organizer");
            var active = new Event { Name = "Cookie swap", CreatedBy = organizer, Date = DateTimeOffset.UtcNow.AddDays(10) };
            var removed = new Event { Name = "Old party", CreatedBy = organizer, Date = DateTimeOffset.UtcNow.AddDays(10), Deleted = true };
            context.Events.AddRange(active, removed);
            context.EventUsers.AddRange(
                new EventUser { Event = active, InviteeEmail = "pending@example.test", Status = "Pending" },
                new EventUser { Event = active, InviteeEmail = "guest@example.test", Status = "Accepted", GuestTokenHash = "hash" },
                new EventUser { Event = active, InviteeEmail = "declined@example.test", Status = "Rejected" },
                new EventUser { Event = active, InviteeEmail = "linked@example.test", Status = "Pending", UserId = "organizer" },
                new EventUser { Event = active, InviteeEmail = "removed@example.test", Status = "Pending", Deleted = true },
                new EventUser { Event = removed, InviteeEmail = "old@example.test", Status = "Pending" });
            await context.SaveChangesAsync();
        }

        var policy = test.Registration();
        Assert.True(await policy.CanRegisterAsync("PENDING@example.test"));
        Assert.True(await policy.CanRegisterAsync("guest@example.test"));
        Assert.False(await policy.CanRegisterAsync("declined@example.test"));
        Assert.False(await policy.CanRegisterAsync("linked@example.test"));
        Assert.False(await policy.CanRegisterAsync("removed@example.test"));
        Assert.False(await policy.CanRegisterAsync("old@example.test"));
    }

    [Fact]
    public async Task TheFirstAccountBecomesTheAdministratorAndNoOneElseDoes()
    {
        var test = new AdministrationTestContext();
        var policy = test.Registration();
        await test.AddUserAsync("first", "first@example.test");

        Assert.True(await policy.TryGrantFirstRunAdministratorAsync("first"));
        Assert.True(await test.Administration().IsAdministratorAsync("first"));
        Assert.False(await policy.TryGrantFirstRunAdministratorAsync("first"));

        await test.AddUserAsync("second", "second@example.test");
        Assert.False(await policy.TryGrantFirstRunAdministratorAsync("second"));
        Assert.False(await test.Administration().IsAdministratorAsync("second"));
    }

    [Fact]
    public async Task UpgradedServersDoNotPromoteAnyExistingAccount()
    {
        var test = new AdministrationTestContext();
        await test.AddUserAsync("existing", "existing@example.test");
        await test.AddUserAsync("newcomer", "newcomer@example.test");

        Assert.False(await test.Registration().TryGrantFirstRunAdministratorAsync("newcomer"));
        await using var context = test.CreateDbContext();
        Assert.Empty(await context.UserRoles.ToListAsync());
    }

    private static async Task SetModeAsync(AdministrationTestContext test, string mode)
    {
        await using var context = test.CreateDbContext();
        context.InstanceSettings.Add(new InstanceSettings { RegistrationMode = mode });
        await context.SaveChangesAsync();
    }

    private static async Task AddFriendInviteAsync(AdministrationTestContext test, string email, string status, bool deleted = false)
    {
        await using var context = test.CreateDbContext();
        var sender = await context.Users.Select(user => user.Id).FirstOrDefaultAsync();
        if (sender is null)
        {
            sender = $"sender-{Guid.NewGuid():N}";
            context.Users.Add(new ApplicationUser { Id = sender, UserName = sender });
        }

        context.PendingFriendInvites.Add(new PendingFriendInvite { SenderUserId = sender, Email = email, Status = status, Deleted = deleted });
        await context.SaveChangesAsync();
    }
}