using Microsoft.EntityFrameworkCore;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using Xunit;

namespace OpenWish.Application.Tests.Services.Administration;

public class AdministrationServiceTests
{
    [Fact]
    public async Task IsAdministratorAsync_RecognizesGrantedAndConfirmedConfiguredAdministratorsOnly()
    {
        var test = new AdministrationTestContext();
        test.Settings.Administrators = ["Operator@Example.test; other@example.test"];
        await test.AddUserAsync("granted", "granted@example.test");
        await test.AddUserAsync("configured", "operator@example.test");
        await test.AddUserAsync("unconfirmed", "other@example.test", confirmed: false);
        await test.AddUserAsync("member", "member@example.test");
        await test.GrantRoleAsync("granted");
        var service = test.Administration();

        Assert.True(await service.IsAdministratorAsync("granted"));
        Assert.True(await service.IsAdministratorAsync("configured"));
        Assert.False(await service.IsAdministratorAsync("unconfirmed"));
        Assert.False(await service.IsAdministratorAsync("member"));
        Assert.False(await service.IsAdministratorAsync("missing"));
        Assert.False(await service.IsAdministratorAsync(null));
    }

    [Fact]
    public async Task EveryConsoleOperation_RefusesPeopleWhoAreNotAdministrators()
    {
        var test = new AdministrationTestContext();
        await test.AddUserAsync("admin", "admin@example.test");
        await test.GrantRoleAsync("admin");
        await test.AddUserAsync("member", "member@example.test");
        var service = test.Administration();

        foreach (var caller in new[] { "member", "missing", "" })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetOverviewAsync(caller));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetUsersAsync(caller, null, 1, 25));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetAdministratorAsync(caller, caller, true));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetAdministratorAsync(caller, "admin", false));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetRegistrationModeAsync(caller));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetRegistrationModeAsync(caller, RegistrationMode.Closed));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SendTestEmailAsync(caller));
        }

        Assert.Empty(test.Emails.TestEmails);
        Assert.Equal(RegistrationMode.Open, await service.GetRegistrationModeAsync("admin"));
        Assert.False(await service.IsAdministratorAsync("member"));
    }

    [Fact]
    public async Task SetAdministratorAsync_GrantsAndRevokesButNeverLeavesTheServerWithoutAnAdministrator()
    {
        var test = new AdministrationTestContext();
        await test.AddUserAsync("first", "first@example.test");
        await test.GrantRoleAsync("first");
        await test.AddUserAsync("second", "second@example.test");
        await test.AddUserAsync("unconfirmed", "new@example.test", confirmed: false);
        var service = test.Administration();

        Assert.Equal(AdministratorChangeResult.LastAdministrator, await service.SetAdministratorAsync("first", "first", false));
        Assert.True(await service.IsAdministratorAsync("first"));

        Assert.Equal(AdministratorChangeResult.EmailNotConfirmed, await service.SetAdministratorAsync("first", "unconfirmed", true));
        Assert.Equal(AdministratorChangeResult.UserNotFound, await service.SetAdministratorAsync("first", "missing", true));
        Assert.Equal(AdministratorChangeResult.Changed, await service.SetAdministratorAsync("first", "second", true));
        Assert.Equal(AdministratorChangeResult.Unchanged, await service.SetAdministratorAsync("first", "second", true));
        Assert.True(await service.IsAdministratorAsync("second"));

        // The second administrator can now remove the first, and then is the last one left.
        Assert.Equal(AdministratorChangeResult.Changed, await service.SetAdministratorAsync("second", "first", false));
        Assert.False(await service.IsAdministratorAsync("first"));
        Assert.Equal(AdministratorChangeResult.LastAdministrator, await service.SetAdministratorAsync("second", "second", false));
        Assert.Equal(AdministratorChangeResult.Unchanged, await service.SetAdministratorAsync("second", "first", false));
    }

    [Fact]
    public async Task SetAdministratorAsync_LeavesConfiguredAdministratorsToTheServerConfiguration()
    {
        var test = new AdministrationTestContext();
        test.Settings.Administrators = ["operator@example.test"];
        await test.AddUserAsync("operator", "operator@example.test");
        await test.AddUserAsync("granted", "granted@example.test");
        await test.GrantRoleAsync("granted");
        var service = test.Administration();

        Assert.Equal(AdministratorChangeResult.SetByConfiguration, await service.SetAdministratorAsync("granted", "operator", false));
        Assert.True(await service.IsAdministratorAsync("operator"));

        // The configured administrator still counts, so the granted one can step down.
        Assert.Equal(AdministratorChangeResult.Changed, await service.SetAdministratorAsync("granted", "granted", false));
        Assert.False(await service.IsAdministratorAsync("granted"));
    }

    [Fact]
    public async Task GetUsersAsync_SearchesPagesAndDescribesEachAccount()
    {
        var test = new AdministrationTestContext();
        test.Settings.Administrators = ["config@example.test"];
        await test.AddUserAsync("admin", "admin@example.test", userName: "Avery");
        await test.GrantRoleAsync("admin");
        await test.AddUserAsync("config", "config@example.test");
        for (var index = 0; index < 5; index++)
        {
            await test.AddUserAsync($"member{index}", $"member{index}@example.test", confirmed: index != 0);
        }

        await using (var context = test.CreateDbContext())
        {
            var locked = await context.Users.SingleAsync(user => user.Id == "member1");
            locked.LockoutEnd = test.Time.Now.AddMinutes(5);
            locked.PasswordHash = "hash";
            context.UserLogins.Add(new() { UserId = "member1", LoginProvider = "Google", ProviderKey = "g-1", ProviderDisplayName = "Google" });
            await context.SaveChangesAsync();
        }

        var service = test.Administration();
        var all = await service.GetUsersAsync("admin", null, 1, 25);
        Assert.Equal(7, all.TotalCount);
        Assert.Equal(AdministratorSource.Granted, all.Users.Single(user => user.Id == "admin").Administrator);
        Assert.True(all.Users.Single(user => user.Id == "admin").IsCurrentUser);
        Assert.Equal("Avery", all.Users.Single(user => user.Id == "admin").DisplayName);
        Assert.Equal(AdministratorSource.Configuration, all.Users.Single(user => user.Id == "config").Administrator);
        Assert.False(all.Users.Single(user => user.Id == "member0").EmailConfirmed);
        var member1 = all.Users.Single(user => user.Id == "member1");
        Assert.True(member1.IsLockedOut);
        Assert.True(member1.HasPassword);
        Assert.Equal(["Google"], member1.ExternalSignIns);

        var search = await service.GetUsersAsync("admin", "  MEMBER ", 1, 2);
        Assert.Equal(5, search.TotalCount);
        Assert.Equal(3, search.PageCount);
        Assert.Equal(2, search.Users.Count);
        Assert.All(search.Users, user => Assert.StartsWith("member", user.Id));

        var pastTheEnd = await service.GetUsersAsync("admin", "member", 99, 2);
        Assert.Equal(3, pastTheEnd.Page);
        Assert.Single(pastTheEnd.Users);

        var clamped = await service.GetUsersAsync("admin", null, 0, 10_000);
        Assert.Equal(1, clamped.Page);
        Assert.Equal(100, clamped.PageSize);
    }

    [Fact]
    public async Task SetRegistrationModeAsync_StoresTheChoiceForEveryone()
    {
        var test = new AdministrationTestContext();
        await test.AddUserAsync("admin", "admin@example.test");
        await test.GrantRoleAsync("admin");
        var service = test.Administration();

        await service.SetRegistrationModeAsync("admin", RegistrationMode.InviteOnly);
        Assert.Equal(RegistrationMode.InviteOnly, await service.GetRegistrationModeAsync("admin"));
        Assert.Equal(RegistrationMode.InviteOnly, (await test.Registration().GetAvailabilityAsync()).Mode);

        await service.SetRegistrationModeAsync("admin", RegistrationMode.Closed);
        await using var context = test.CreateDbContext();
        var row = await context.InstanceSettings.SingleAsync();
        Assert.Equal("Closed", row.RegistrationMode);
        Assert.Equal("admin", row.UpdatedByUserId);
        Assert.Equal(test.Time.Now, row.UpdatedOn);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.SetRegistrationModeAsync("admin", (RegistrationMode)42));
    }

    [Fact]
    public async Task SendTestEmailAsync_SendsOnlyToTheAdministratorsOwnAddressAndPacesRepeats()
    {
        var test = new AdministrationTestContext();
        var adminId = $"admin-{Guid.NewGuid():N}";
        await test.AddUserAsync(adminId, "admin@example.test");
        await test.GrantRoleAsync(adminId);
        var service = test.Administration();

        Assert.Equal(AdminTestEmailResult.Sent, await service.SendTestEmailAsync(adminId));
        Assert.Equal(["admin@example.test"], test.Emails.TestEmails);

        Assert.Equal(AdminTestEmailResult.TooSoon, await service.SendTestEmailAsync(adminId));
        Assert.Single(test.Emails.TestEmails);

        test.Time.Now += TimeSpan.FromSeconds(31);
        test.Emails.Accept = false;
        Assert.Equal(AdminTestEmailResult.Failed, await service.SendTestEmailAsync(adminId));
    }

    [Fact]
    public async Task SendTestEmailAsync_ExplainsWhyNothingWasSent()
    {
        var test = new AdministrationTestContext();
        test.Settings.EmailConfig = null;
        test.Settings.Administrators = ["configured@example.test"];
        var adminId = $"admin-{Guid.NewGuid():N}";
        await test.AddUserAsync(adminId, "admin@example.test");
        await test.GrantRoleAsync(adminId);

        Assert.Equal(AdminTestEmailResult.NotConfigured, await test.Administration().SendTestEmailAsync(adminId));

        test.Settings.EmailConfig = new() { SmtpHost = "smtp.example.test", SmtpFrom = "wishes@example.test" };
        var unconfirmedId = $"unconfirmed-{Guid.NewGuid():N}";
        await test.AddUserAsync(unconfirmedId, "unconfirmed@example.test", confirmed: false);
        await test.GrantRoleAsync(unconfirmedId);
        Assert.Equal(AdminTestEmailResult.NoConfirmedAddress, await test.Administration().SendTestEmailAsync(unconfirmedId));
        Assert.Empty(test.Emails.TestEmails);
    }

    [Fact]
    public async Task GetOverviewAsync_SummarizesTheServerWithoutExposingSecrets()
    {
        var test = new AdministrationTestContext();
        test.Settings.OwnDatabaseUpgrades = true;
        await test.AddUserAsync("admin", "admin@example.test");
        await test.GrantRoleAsync("admin");
        await test.AddUserAsync("member", "member@example.test");

        var overview = await test.Administration().GetOverviewAsync("admin");

        Assert.Equal("9.9.9-test", overview.AppVersion);
        Assert.Equal(2, overview.AccountCount);
        Assert.Equal(1, overview.AdministratorCount);
        Assert.Equal(RegistrationMode.Open, overview.RegistrationMode);
        Assert.True(overview.Email.IsConfigured);
        Assert.Equal("smtp.example.test", overview.Email.Host);
        Assert.Equal(587, overview.Email.Port);
        Assert.Equal("wishes@example.test", overview.Email.FromAddress);
        Assert.DoesNotContain("secret", overview.ToString(), StringComparison.Ordinal);
        // The in-memory provider has no migrations, so the status is reported as unknown rather than failing.
        Assert.False(overview.Database.IsAvailable);
        Assert.True(overview.Database.AppliesMigrationsAtStartup);
    }
}