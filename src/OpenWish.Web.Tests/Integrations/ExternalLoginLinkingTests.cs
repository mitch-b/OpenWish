using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Services;
using OpenWish.Web.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

/// <summary>
/// External sign-in must never hand a local account to someone who has not proven they own its address,
/// and must not reveal which addresses are registered.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class ExternalLoginLinkingTests(OpenWishAppFactory factory)
{
    private const string Password = "OpenWish-Test-42!";
    private const string ReturnUrl = "/wishlists";

    [Fact]
    public async Task VerifiedSignIn_ClaimsAPreRegisteredUnconfirmedAccountAndRemovesTheAttackersPassword()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var email = Unique("victim");
        using (var attacker = CreateBrowser(host))
        {
            Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(attacker, email)).StatusCode);
        }

        // The attacker also attaches a provider account of their own.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddLoginAsync((await users.FindByEmailAsync(email))!, new UserLoginInfo(
                TestExternalLoginHandler.SchemeName, "attacker-" + ProviderKey(email), "Test external provider"))).Succeeded);
        }

        var before = await FindUserAsync(host, email);
        Assert.False(before.EmailConfirmed);
        Assert.NotNull(before.PasswordHash);

        // An invitation link lets the attacker befriend the address before it is confirmed.
        var attackerId = await CreateConfirmedUserAsync(host, Unique("attacker"));
        await BefriendAsync(host, attackerId, before.Id);
        var lateInviterId = await CreateConfirmedUserAsync(host, Unique("late-inviter"));
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync())
        {
            context.PendingFriendInvites.Add(new PendingFriendInvite { SenderUserId = lateInviterId, Email = email, InviteDate = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync();
        }

        using var victim = CreateBrowser(host);
        var page = await ReadPageAsync(await StartExternalSignInAsync(victim, email, verified: true));
        Assert.True(page.Contains("value=\"linkExisting\""));
        Assert.True(page.Contains("never confirmed"));

        using var linked = await PostFormAsync(victim, page, "linkExisting", new("LinkExisting.Email", email));
        Assert.Equal(HttpStatusCode.Redirect, linked.StatusCode);
        Assert.Equal(ReturnUrl, Location(linked));
        AssertPersistentSignIn(linked);
        Assert.Equal(HttpStatusCode.OK, (await victim.Client.GetAsync("Account/Manage")).StatusCode);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var after = (await users.FindByEmailAsync(email))!;
            Assert.Equal(before.Id, after.Id);
            Assert.True(after.EmailConfirmed);
            Assert.Null(after.PasswordHash);
            Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
            var login = Assert.Single(await users.GetLoginsAsync(after));
            Assert.Equal(TestExternalLoginHandler.SchemeName, login.LoginProvider);
            Assert.Equal(ProviderKey(email), login.ProviderKey);
        }

        Assert.Equal(0, await ActiveFriendshipsAsync(host, before.Id));

        // An invitation registration that finishes after the claim cannot befriend the claimed account.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var friends = scope.ServiceProvider.GetRequiredService<IFriendService>();
            Assert.False(await friends.CreateFriendshipFromInviteAsync(before.Id, lateInviterId));
        }
        Assert.Equal(0, await ActiveFriendshipsAsync(host, before.Id));

        using var attackerAgain = CreateBrowser(host);
        using var passwordSignIn = await PasswordSignInAsync(attackerAgain, email, Password);
        Assert.Equal(HttpStatusCode.OK, passwordSignIn.StatusCode);
        Assert.Contains("Check your email and password", await passwordSignIn.Content.ReadAsStringAsync());
        Assert.NotEqual(HttpStatusCode.OK, (await attackerAgain.Client.GetAsync("Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task UnverifiedProviderEmail_NeverLinksAndLooksLikeANewSignUp()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var registered = Unique("registered");
        var unregistered = Unique("unregistered");
        using (var attacker = CreateBrowser(host))
        {
            Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(attacker, registered)).StatusCode);
        }

        var before = await FindUserAsync(host, registered);

        using var existingBrowser = CreateBrowser(host);
        var existingPage = await ReadPageAsync(await StartExternalSignInAsync(existingBrowser, registered, verified: false));
        using var newBrowser = CreateBrowser(host);
        var newPage = await ReadPageAsync(await StartExternalSignInAsync(newBrowser, unregistered, verified: false));
        foreach (var page in new[] { existingPage, newPage })
        {
            Assert.True(page.Contains("value=\"confirmation\""));
            Assert.False(page.Contains("value=\"linkExisting\""));
            Assert.False(page.Contains("We found an OpenWish account"));
        }

        using var existingSubmit = await PostFormAsync(existingBrowser, existingPage, "confirmation", new("Input.Email", registered));
        using var newSubmit = await PostFormAsync(newBrowser, newPage, "confirmation", new("Input.Email", unregistered));
        Assert.Equal(HttpStatusCode.Redirect, existingSubmit.StatusCode);
        Assert.Equal(newSubmit.StatusCode, existingSubmit.StatusCode);
        Assert.Equal(
            Location(newSubmit).Replace(Uri.EscapeDataString(unregistered), "{email}"),
            Location(existingSubmit).Replace(Uri.EscapeDataString(registered), "{email}"));

        // A forged link request is refused too, because the provider never vouched for the address.
        using var forged = await PostFormAsync(existingBrowser, existingPage, "linkExisting", new("LinkExisting.Email", registered));
        Assert.Equal(HttpStatusCode.Redirect, forged.StatusCode);
        Assert.StartsWith("/Account/Login", Location(forged));

        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var after = (await users.FindByEmailAsync(registered))!;
        Assert.Empty(await users.GetLoginsAsync(after));
        Assert.Equal(before.PasswordHash, after.PasswordHash);
        Assert.Equal(before.SecurityStamp, after.SecurityStamp);
        Assert.False(after.EmailConfirmed);
    }

    [Fact]
    public async Task VerifiedSignIn_LinksAConfirmedAccountAndKeepsItsPassword()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var email = Unique("confirmed");
        string userId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            userId = user.Id;
        }

        using var browser = CreateBrowser(host);
        var page = await ReadPageAsync(await StartExternalSignInAsync(browser, email, verified: true));
        Assert.True(page.Contains("value=\"linkExisting\""));
        Assert.False(page.Contains("never confirmed"));

        using var linked = await PostFormAsync(browser, page, "linkExisting", new("LinkExisting.Email", email));
        Assert.Equal(HttpStatusCode.Redirect, linked.StatusCode);
        Assert.Equal(ReturnUrl, Location(linked));

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(userId))!;
            Assert.True(await users.CheckPasswordAsync(user, Password));
            Assert.Single(await users.GetLoginsAsync(user));
        }

        // The linked provider now signs straight in.
        using var returning = CreateBrowser(host);
        using var callback = await StartExternalSignInAsync(returning, email, verified: true);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal(ReturnUrl, Location(callback));
        AssertPersistentSignIn(callback);
    }

    [Fact]
    public async Task PersistentSignIn_StillHonorsSecurityStampChangesAndPasswordOptOut()
    {
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero)));
        var email = Unique("remember");
        await CreateConfirmedUserAsync(host, email);
        await LinkProviderAsync(host, email);
        using var browser = CreateBrowser(host);
        using var callback = await StartExternalSignInAsync(browser, email, verified: true);
        AssertPersistentSignIn(callback);
        using var renewed = await browser.Client.GetAsync("Account/Manage");
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        AssertPersistentSignIn(renewed);

        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await users.UpdateSecurityStampAsync((await users.FindByEmailAsync(email))!)).Succeeded);
        using var rejected = await browser.Client.GetAsync("Account/Manage");
        Assert.Equal(HttpStatusCode.Redirect, rejected.StatusCode);
        Assert.StartsWith("/Account/Login", Location(rejected));

        using var password = await PasswordSignInAsync(browser, email, Password);
        Assert.Null(ApplicationCookie(password).Expires);
    }

    [Fact]
    public async Task ConfiguredKeyDirectory_KeepsAccountTokensValidAcrossHosts()
    {
        var keys = Directory.CreateTempSubdirectory();
        try
        {
            void configure(IWebHostBuilder builder) => builder.UseSetting("OpenWishSettings:DataProtectionKeysPath", keys.FullName);
            var email = Unique("restart");
            string token;
            await using (var first = factory.WithWebHostBuilder(configure))
            {
                await CreateConfirmedUserAsync(first, email);
                await using var scope = first.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                token = await users.GeneratePasswordResetTokenAsync((await users.FindByEmailAsync(email))!);
            }

            Assert.NotEmpty(keys.GetFiles("key-*.xml"));
            await using var second = factory.WithWebHostBuilder(configure);
            await using var secondScope = second.Services.CreateAsyncScope();
            var manager = secondScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True(await manager.VerifyUserTokenAsync((await manager.FindByEmailAsync(email))!,
                manager.Options.Tokens.PasswordResetTokenProvider, UserManager<ApplicationUser>.ResetPasswordTokenPurpose, token));
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task NewAddress_CreatesAnAccountWithTheProviderLinkedAndAsksForConfirmation()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var email = Unique("new");

        using var browser = CreateBrowser(host);
        var page = await ReadPageAsync(await StartExternalSignInAsync(browser, email, verified: true));
        Assert.True(page.Contains("value=\"confirmation\""));

        using var created = await PostFormAsync(browser, page, "confirmation", new("Input.Email", email));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        Assert.StartsWith("/Account/RegisterConfirmation", Location(created));
        await host.Services.WaitForAccountEmailsAsync();
        Assert.Single(factory.Emails.Messages, message => message.To == email);

        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        Assert.False(user.EmailConfirmed);
        Assert.Equal(ProviderKey(email), Assert.Single(await users.GetLoginsAsync(user)).ProviderKey);
    }

    [Fact]
    public async Task VerifiedSignIn_ClaimsAnUnconfirmedAccountLinkedBeforeVerificationWasRequired()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var email = Unique("prelinked");
        using (var attacker = CreateBrowser(host))
        {
            Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(attacker, email)).StatusCode);
        }

        await LinkProviderAsync(host, email);
        var before = await FindUserAsync(host, email);

        using var victim = CreateBrowser(host);
        var page = await ReadPageAsync(await StartExternalSignInAsync(victim, email, verified: true));
        Assert.True(page.Contains("value=\"linkExisting\""));
        Assert.True(page.Contains("never confirmed"));

        using var linked = await PostFormAsync(victim, page, "linkExisting", new("LinkExisting.Email", email));
        Assert.Equal(HttpStatusCode.Redirect, linked.StatusCode);
        Assert.Equal(ReturnUrl, Location(linked));

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var after = (await users.FindByIdAsync(before.Id))!;
            Assert.True(after.EmailConfirmed);
            Assert.Null(after.PasswordHash);
            Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
            Assert.Equal(ProviderKey(email), Assert.Single(await users.GetLoginsAsync(after)).ProviderKey);
        }
    }

    [Fact]
    public async Task UnverifiedRepeatSignIn_LooksTheSameForANewAccountAndARegisteredAddress()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var registered = Unique("registered-repeat");
        var created = Unique("created-repeat");
        using (var attacker = CreateBrowser(host))
        {
            Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(attacker, registered)).StatusCode);
        }

        foreach (var email in new[] { registered, created })
        {
            using var first = CreateBrowser(host);
            var page = await ReadPageAsync(await StartExternalSignInAsync(first, email, verified: false));
            using var submit = await PostFormAsync(first, page, "confirmation", new("Input.Email", email));
            Assert.StartsWith("/Account/RegisterConfirmation", Location(submit));
        }

        await host.Services.WaitForAccountEmailsAsync();
        Assert.Single(factory.Emails.Messages, message => message.To == created);

        // Signing in again shows the sign-up step for both, and submitting it resends the confirmation for the
        // account this provider created.
        foreach (var email in new[] { registered, created })
        {
            using var again = CreateBrowser(host);
            var page = await ReadPageAsync(await StartExternalSignInAsync(again, email, verified: false));
            Assert.True(page.Contains("value=\"confirmation\""));
            Assert.False(page.Contains("value=\"linkExisting\""));
            using var submit = await PostFormAsync(again, page, "confirmation", new("Input.Email", email));
            Assert.StartsWith("/Account/RegisterConfirmation", Location(submit));
        }

        await host.Services.WaitForAccountEmailsAsync();
        Assert.Equal(2, factory.Emails.Messages.Count(message => message.To == created));
        var registeredUser = await FindUserAsync(host, registered);
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Empty(await users.GetLoginsAsync(registeredUser));
    }

    [Fact]
    public async Task EmailLimit_RefusesNewAndRegisteredAddressesTheSameWay()
    {
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("OpenWishSettings:AccountEmails:HourlyLimitPerSource", "1"));
        var registered = Unique("registered-limited");
        var created = Unique("created-limited");
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.CreateAsync(new ApplicationUser { UserName = registered, Email = registered }, Password)).Succeeded);
        }

        using (var earlier = CreateBrowser(host))
        {
            Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(earlier, Unique("earlier"))).StatusCode);
        }

        var locations = new List<string>();
        foreach (var email in new[] { registered, created })
        {
            using var browser = CreateBrowser(host);
            var page = await ReadPageAsync(await StartExternalSignInAsync(browser, email, verified: false));
            using var submit = await PostFormAsync(browser, page, "confirmation", new("Input.Email", email));
            locations.Add(Location(submit));
        }

        Assert.StartsWith("/Account/Login", locations[0]);
        Assert.Equal(locations[0], locations[1]);
        await host.Services.WaitForAccountEmailsAsync();
        Assert.DoesNotContain(factory.Emails.Messages, message => message.To == registered || message.To == created);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(created));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedProviderEmail_ResendsConfirmationOnlyForAnAccountTheProviderCreated(bool attackerUsedPassword)
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var email = Unique("stored");
        if (attackerUsedPassword)
        {
            using var attacker = CreateBrowser(host);
            Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(attacker, email)).StatusCode);
        }
        else
        {
            await using var scope = host.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.CreateAsync(new ApplicationUser { UserName = email, Email = email })).Succeeded);
        }

        await LinkProviderAsync(host, email);
        await host.Services.WaitForAccountEmailsAsync();
        var sent = factory.Emails.Messages.Count(message => message.To == email);
        var before = await FindUserAsync(host, email);

        // The same provider account now reports a different address.
        using var victim = CreateBrowser(host);
        using var callback = await StartExternalSignInAsync(victim, Unique("changed"), verified: true, ProviderKey(email));
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        await host.Services.WaitForAccountEmailsAsync();

        var after = await FindUserAsync(host, email);
        Assert.False(after.EmailConfirmed);
        Assert.Equal(before.PasswordHash, after.PasswordHash);
        if (attackerUsedPassword)
        {
            Assert.StartsWith("/Account/Login", Location(callback));
            Assert.Equal(sent, factory.Emails.Messages.Count(message => message.To == email));
        }
        else
        {
            Assert.StartsWith("/Account/RegisterConfirmation", Location(callback));
            Assert.Equal(sent + 1, factory.Emails.Messages.Count(message => message.To == email));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnverifiedSignIn_DoesNotResendConfirmationForAnAccountLinkedByAnEarlierRelease(bool attackerUsedPassword)
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var email = Unique("prelinked-unverified");
        if (attackerUsedPassword)
        {
            using var attacker = CreateBrowser(host);
            Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(attacker, email)).StatusCode);
        }
        else
        {
            // The attacker signed up through a provider account of their own that claimed this address.
            await using var scope = host.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = email, Email = email };
            Assert.True((await users.CreateAsync(user)).Succeeded);
            Assert.True((await users.AddLoginAsync(user, new UserLoginInfo(
                TestExternalLoginHandler.SchemeName, "attacker-" + ProviderKey(email), "Test external provider"))).Succeeded);
        }

        await LinkProviderAsync(host, email);
        await host.Services.WaitForAccountEmailsAsync();
        var sent = factory.Emails.Messages.Count(message => message.To == email);
        var before = await FindUserAsync(host, email);

        using var victim = CreateBrowser(host);
        var page = await ReadPageAsync(await StartExternalSignInAsync(victim, email, verified: false));
        Assert.True(page.Contains("value=\"confirmation\""));
        using var submit = await PostFormAsync(victim, page, "confirmation", new("Input.Email", email));
        Assert.StartsWith("/Account/RegisterConfirmation", Location(submit));

        await host.Services.WaitForAccountEmailsAsync();
        Assert.Equal(sent, factory.Emails.Messages.Count(message => message.To == email));
        var after = await FindUserAsync(host, email);
        Assert.False(after.EmailConfirmed);
        Assert.Equal(before.PasswordHash, after.PasswordHash);
    }

    [Fact]
    public async Task ClaimInterruptedByAnInvitation_LeavesTheAccountUnconfirmedAndARetryRemovesTheFriendship()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        var email = Unique("interrupted");
        using (var attacker = CreateBrowser(host))
        {
            Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(attacker, email)).StatusCode);
        }

        var inviterId = await CreateConfirmedUserAsync(host, Unique("inviter"));
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync())
        {
            context.PendingFriendInvites.Add(new PendingFriendInvite { SenderUserId = inviterId, Email = email, InviteDate = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync();
        }

        await using (var scope = host.Services.CreateAsyncScope())
        {
            // The claim read the account, then an invitation registration finished before the claim wrote it.
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var friends = scope.ServiceProvider.GetRequiredService<IFriendService>();
            var claimed = (await users.FindByEmailAsync(email))!;
            Assert.True(await friends.CreateFriendshipFromInviteAsync(claimed.Id, inviterId));
            var result = await ExternalAccountLinking.ClaimUnconfirmedAccountAsync(
                users, scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>(), friends, claimed);
            Assert.False(result.Succeeded);
        }

        var interrupted = await FindUserAsync(host, email);
        Assert.False(interrupted.EmailConfirmed);
        Assert.Equal(2, await ActiveFriendshipsAsync(host, interrupted.Id));

        using var victim = CreateBrowser(host);
        var page = await ReadPageAsync(await StartExternalSignInAsync(victim, email, verified: true));
        using var linked = await PostFormAsync(victim, page, "linkExisting", new("LinkExisting.Email", email));
        Assert.Equal(ReturnUrl, Location(linked));

        var after = await FindUserAsync(host, email);
        Assert.True(after.EmailConfirmed);
        Assert.Null(after.PasswordHash);
        Assert.Equal(0, await ActiveFriendshipsAsync(host, after.Id));
    }

    [Theory]
    [InlineData("person@gmail.com", null, true)]
    [InlineData("person@GoogleMail.com", null, true)]
    [InlineData("person@example.test", null, false)]
    [InlineData("person@example.test", "other.test", false)]
    [InlineData("person@example.test", "example.test", true)]
    public void GoogleEmails_AreTrustedOnlyWhereGoogleIsAuthoritative(string email, string? hostedDomain, bool trusted)
    {
        List<Claim> claims = [new(ClaimTypes.Email, email), new(ExternalAccountLinking.EmailVerifiedClaimType, "True")];
        if (hostedDomain is not null)
        {
            claims.Add(new(ExternalAccountLinking.HostedDomainClaimType, hostedDomain));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        Assert.Equal(trusted, ExternalAccountLinking.IsEmailVerified(
            new ExternalLoginInfo(principal, GoogleDefaults.AuthenticationScheme, "google-key", "Google")));
        Assert.True(ExternalAccountLinking.IsEmailVerified(
            new ExternalLoginInfo(principal, TestExternalLoginHandler.SchemeName, "key", "Test")));
        claims[1] = new(ExternalAccountLinking.EmailVerifiedClaimType, "false");
        Assert.False(ExternalAccountLinking.IsEmailVerified(new ExternalLoginInfo(
            new ClaimsPrincipal(new ClaimsIdentity(claims, "test")), TestExternalLoginHandler.SchemeName, "key", "Test")));
    }

    private static SetCookieHeaderValue ApplicationCookie(HttpResponseMessage response) =>
        Assert.Single(SetCookieHeaderValue.ParseList(response.Headers.GetValues("Set-Cookie").ToList()),
            cookie => cookie.Name == ".AspNetCore.Identity.Application" && cookie.Value.HasValue && cookie.Value.Length > 0);

    private static void AssertPersistentSignIn(HttpResponseMessage response)
    {
        var cookie = ApplicationCookie(response);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal(Microsoft.Net.Http.Headers.SameSiteMode.Lax, cookie.SameSite);
        Assert.NotNull(cookie.Expires);
        Assert.InRange(cookie.Expires.Value, DateTimeOffset.UtcNow.AddDays(30).AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private static string Location(HttpResponseMessage response) =>
        new Uri(new Uri("https://localhost/"), response.Headers.Location!).PathAndQuery;

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.test";

    private static string ProviderKey(string email) => "key-" + email;

    private static OpenWishBrowser CreateBrowser(WebApplicationFactory<Program> host) =>
        new(host.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") }), host.Services);

    private static async Task<ApplicationUser> FindUserAsync(WebApplicationFactory<Program> host, string email)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.FindByEmailAsync(email))!;
    }

    /// <summary>Links the test provider the way earlier releases did, without checking the account first.</summary>
    private static async Task LinkProviderAsync(WebApplicationFactory<Program> host, string email)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        Assert.True((await users.AddLoginAsync(user, new UserLoginInfo(
            TestExternalLoginHandler.SchemeName, ProviderKey(email), "Test external provider"))).Succeeded);
    }

    private static async Task<string> CreateConfirmedUserAsync(WebApplicationFactory<Program> host, string email)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        return user.Id;
    }

    private static async Task BefriendAsync(WebApplicationFactory<Program> host, string userId, string friendId)
    {
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync();
        var now = DateTimeOffset.UtcNow;
        context.Friends.AddRange(
            new Friend { UserId = userId, FriendUserId = friendId, FriendshipDate = now },
            new Friend { UserId = friendId, FriendUserId = userId, FriendshipDate = now });
        await context.SaveChangesAsync();
    }

    private static async Task<int> ActiveFriendshipsAsync(WebApplicationFactory<Program> host, string userId)
    {
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync();
        return await context.Friends.CountAsync(f => !f.Deleted && (f.UserId == userId || f.FriendUserId == userId));
    }

    private static async Task<HttpResponseMessage> RegisterAsync(OpenWishBrowser browser, string email)
    {
        const string path = "Account/Register";
        var fields = OpenWishBrowser.FormFields(await browser.GetPageAsync(path), "register");
        fields.Add(new("Input.Email", email));
        fields.Add(new("Input.Password", Password));
        fields.Add(new("Input.ConfirmPassword", Password));
        return await browser.Client.PostAsync(path, new FormUrlEncodedContent(fields));
    }

    private static async Task<HttpResponseMessage> PasswordSignInAsync(OpenWishBrowser browser, string email, string password)
    {
        const string path = "Account/Login";
        var fields = OpenWishBrowser.FormFields(await browser.GetPageAsync(path), "login");
        fields.Add(new("Input.Email", email));
        fields.Add(new("Input.Password", password));
        return await browser.Client.PostAsync(path, new FormUrlEncodedContent(fields));
    }

    /// <summary>Signs in with the test provider and follows its redirect to the external login callback.</summary>
    private static async Task<HttpResponseMessage> StartExternalSignInAsync(OpenWishBrowser browser, string email, bool verified,
        string? providerKey = null)
    {
        var loginPage = await browser.GetPageAsync("Account/Login?ReturnUrl=" + Uri.EscapeDataString(ReturnUrl));
        using var request = new HttpRequestMessage(HttpMethod.Post, "Account/PerformExternalLogin")
        {
            Content = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", OpenWishBrowser.AntiforgeryToken(loginPage)),
                new("provider", TestExternalLoginHandler.SchemeName),
                new("returnUrl", OpenWishBrowser.ExternalLoginReturnUrl(loginPage))
            ])
        };
        request.Headers.Add(TestExternalLoginHandler.ProviderKeyHeader, providerKey ?? ProviderKey(email));
        request.Headers.Add(TestExternalLoginHandler.EmailHeader, email);
        request.Headers.Add(TestExternalLoginHandler.EmailVerifiedHeader, verified ? "true" : "false");
        using var challenge = await browser.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        return await browser.Client.GetAsync(challenge.Headers.Location);
    }

    private static async Task<CallbackPage> ReadPageAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var content = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"Expected a page but got {(int)response.StatusCode}: {content}");
            return new(response.RequestMessage!.RequestUri!.PathAndQuery, content);
        }
    }

    /// <summary>Submits a form on the callback page, the way the browser posts it back to the same URL.</summary>
    private static Task<HttpResponseMessage> PostFormAsync(OpenWishBrowser browser, CallbackPage page, string form,
        KeyValuePair<string, string> field)
    {
        List<KeyValuePair<string, string>> fields = page.Html.Contains($"value=\"{form}\"", StringComparison.Ordinal)
            ? OpenWishBrowser.FormFields(page.Html, form)
            : [new("_handler", form), new("__RequestVerificationToken", OpenWishBrowser.AntiforgeryToken(page.Html))];
        fields.Add(field);
        return browser.Client.PostAsync(page.Url, new FormUrlEncodedContent(fields));
    }

    private sealed record CallbackPage(string Url, string Html)
    {
        public bool Contains(string text) => Html.Contains(text, StringComparison.Ordinal);
    }
}