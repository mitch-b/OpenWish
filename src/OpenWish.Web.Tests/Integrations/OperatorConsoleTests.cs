using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

/// <summary>
/// The operator console is reachable only by administrators, and the registration mode it sets is enforced on
/// every way to create an account without revealing which addresses were invited or registered.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class OperatorConsoleTests(OpenWishAppFactory factory)
{
    private const string Password = "OpenWish-Test-42!";
    private const string AdminEmail = "playwright-admin@openwish.local";

    [Fact]
    public async Task Console_IsOnlyReachableByAdministrators()
    {
        using var anonymous = factory.CreateBrowser();
        using var anonymousResponse = await anonymous.Client.GetAsync("admin");
        Assert.Equal(HttpStatusCode.Redirect, anonymousResponse.StatusCode);
        Assert.Contains("Account/Login", anonymousResponse.Headers.Location!.OriginalString, StringComparison.Ordinal);

        using var member = factory.CreateBrowser();
        await member.SignInAsync("owner");
        using var memberResponse = await member.Client.GetAsync("admin?section=people");
        Assert.Equal(HttpStatusCode.Redirect, memberResponse.StatusCode);
        Assert.Contains("Account/AccessDenied", memberResponse.Headers.Location!.OriginalString, StringComparison.Ordinal);
        var memberHome = await member.GetPageAsync("");
        Assert.DoesNotContain("nav-administration", memberHome, StringComparison.Ordinal);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            member.UseAsync<IAdministrationService, AdminUserPage>((admin, userId) => admin.GetUsersAsync(userId, null, 1, 25)));

        using var administrator = factory.CreateBrowser();
        await administrator.SignInAsync("admin");
        var console = await administrator.GetPageAsync("admin?section=people");
        Assert.Contains("data-testid=\"admin-console\"", console, StringComparison.Ordinal);
        Assert.Contains(AdminEmail, console, StringComparison.Ordinal);
        Assert.Contains("Administrator through the server configuration", WebUtility.HtmlDecode(console), StringComparison.Ordinal);
        Assert.Contains("nav-administration", await administrator.GetPageAsync(""), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GrantedAdministrators_GainAndLoseTheConsoleImmediately()
    {
        using var administrator = factory.CreateBrowser();
        await administrator.SignInAsync("admin");
        using var friend = factory.CreateBrowser();
        await friend.SignInAsync("friend2");

        Assert.Equal(HttpStatusCode.Redirect, (await friend.Client.GetAsync("admin")).StatusCode);
        Assert.Equal(AdministratorChangeResult.Changed, await administrator.UseAsync<IAdministrationService, AdministratorChangeResult>(
            (admin, userId) => admin.SetAdministratorAsync(userId, friend.UserId, true)));
        try
        {
            // The existing sign-in cookie is enough; no new sign-in is needed.
            Assert.Contains("data-testid=\"admin-console\"", await friend.GetPageAsync("admin"), StringComparison.Ordinal);
        }
        finally
        {
            Assert.Equal(AdministratorChangeResult.Changed, await administrator.UseAsync<IAdministrationService, AdministratorChangeResult>(
                (admin, userId) => admin.SetAdministratorAsync(userId, friend.UserId, false)));
        }

        Assert.Equal(HttpStatusCode.Redirect, (await friend.Client.GetAsync("admin")).StatusCode);
    }

    [Fact]
    public async Task Overview_ReportsTheAppliedMigrationsOnTheRealDatabase()
    {
        using var administrator = factory.CreateBrowser();
        await administrator.SignInAsync("admin");

        var overview = await administrator.UseAsync<IAdministrationService, AdminOverviewModel>(
            (admin, userId) => admin.GetOverviewAsync(userId));

        Assert.True(overview.Database.IsAvailable);
        Assert.True(overview.Database.IsUpToDate);
        Assert.True(overview.Database.AppliesMigrationsAtStartup);
        Assert.EndsWith("_AddInstanceSettings", overview.Database.LatestAppliedMigration, StringComparison.Ordinal);
        Assert.True(overview.AdministratorCount >= 1);
    }

    [Fact]
    public async Task TestEmail_GoesOnlyToTheAdministratorsOwnAddress()
    {
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("OpenWishSettings:EmailConfig:SmtpHost", "smtp.example.test");
            builder.UseSetting("OpenWishSettings:EmailConfig:SmtpFrom", "wishes@example.test");
        });
        using var administrator = new OpenWishBrowser(
            host.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") }), host.Services);
        await administrator.SignInAsync("admin");
        var before = factory.Emails.Messages.Count(message => message.To == AdminEmail);

        var result = await administrator.UseAsync<IAdministrationService, AdminTestEmailResult>(
            (admin, userId) => admin.SendTestEmailAsync(userId));

        Assert.True(result is AdminTestEmailResult.Sent or AdminTestEmailResult.TooSoon);
        if (result == AdminTestEmailResult.Sent)
        {
            var messages = factory.Emails.Messages.Where(message => message.To == AdminEmail).ToList();
            Assert.Equal(before + 1, messages.Count);
            Assert.Equal("OpenWish email is working", messages[^1].Subject);
        }
    }

    [Fact]
    public async Task RegistrationModes_AreEnforcedOnTheSignUpForm()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var administrator = CreateBrowser(host);
        await administrator.SignInAsync("admin");
        using var visitor = CreateBrowser(host);
        var openPage = await visitor.GetPageAsync("Account/Register");
        Assert.DoesNotContain("registration-invite-only", openPage, StringComparison.Ordinal);
        Assert.DoesNotContain("registration-first-run", openPage, StringComparison.Ordinal);
        var existing = Unique("existing");
        await CreateConfirmedUserAsync(host, existing);

        try
        {
            await SetModeAsync(administrator, RegistrationMode.InviteOnly);
            var invitePage = await visitor.GetPageAsync("Account/Register");
            Assert.Contains("registration-invite-only", invitePage, StringComparison.Ordinal);
            Assert.Contains("Account/Register", await visitor.GetPageAsync("Account/Login"), StringComparison.Ordinal);

            // An uninvited address gets the same response as a sign-up, and its owner is told by email.
            var stranger = Unique("stranger");
            using (var response = await RegisterAsync(visitor, host, stranger))
            {
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                Assert.Contains("Account/RegisterConfirmation", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
            }

            Assert.Null(await FindUserAsync(host, stranger));
            Assert.Equal("You need an invitation to join", Assert.Single(MessagesTo(stranger)).Subject);

            // An existing account looks the same and receives nothing.
            using (var response = await RegisterAsync(visitor, host, existing))
            {
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                Assert.Contains("Account/RegisterConfirmation", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
            }

            Assert.Empty(MessagesTo(existing));

            // A pending friend invitation opens the door for exactly that address.
            var invited = Unique("invited");
            await using (var context = await host.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync())
            {
                context.PendingFriendInvites.Add(new PendingFriendInvite { SenderUserId = administrator.UserId, Email = invited.ToUpperInvariant(), InviteDate = DateTimeOffset.UtcNow });
                await context.SaveChangesAsync();
            }

            using (var response = await RegisterAsync(visitor, host, invited))
            {
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            }

            Assert.NotNull(await FindUserAsync(host, invited));
            Assert.Equal("Confirm your email", Assert.Single(MessagesTo(invited)).Subject);

            // Closed: the form is gone, a stale form post creates nothing, and sign-up links disappear.
            var staleForm = OpenWishBrowser.FormFields(await visitor.GetPageAsync("Account/Register"), "register");
            await SetModeAsync(administrator, RegistrationMode.Closed);
            var closedPage = await visitor.GetPageAsync("Account/Register");
            Assert.Contains("registration-closed", closedPage, StringComparison.Ordinal);
            Assert.DoesNotContain("value=\"register\"", closedPage, StringComparison.Ordinal);
            Assert.DoesNotContain("href=\"Account/Register\"", await visitor.GetPageAsync("Account/Login"), StringComparison.Ordinal);
            // The home page may stream: check the final render, which replaces any first flush in the same response.
            var closedHome = FinalStreamedRender(await visitor.GetPageAsync(""));
            Assert.DoesNotContain("href=\"Account/Register\"", closedHome, StringComparison.Ordinal);
            Assert.DoesNotContain("href=\"/Account/Register\"", closedHome, StringComparison.Ordinal);

            var late = Unique("late");
            staleForm.Add(new("Input.Email", late));
            staleForm.Add(new("Input.Password", Password));
            staleForm.Add(new("Input.ConfirmPassword", Password));
            using (var response = await visitor.Client.PostAsync("Account/Register", new FormUrlEncodedContent(staleForm)))
            {
                // The sign-up form is no longer rendered, so Blazor refuses to bind a post to it.
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            await host.Services.WaitForAccountEmailsAsync();
            Assert.Null(await FindUserAsync(host, late));
            Assert.Empty(MessagesTo(late));

            // Existing accounts keep signing in.
            using var returning = CreateBrowser(host);
            Assert.Contains("data-testid=\"admin-console\"", await administrator.GetPageAsync("admin"), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.OK, (await returning.Client.GetAsync("Account/Login")).StatusCode);
        }
        finally
        {
            await SetModeAsync(administrator, RegistrationMode.Open);
        }

        Assert.Contains("href=\"Account/Register\"", await visitor.GetPageAsync("Account/Login"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RegistrationModes_ApplyToExternalSignUpButNotExistingAccounts()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var administrator = CreateBrowser(host);
        await administrator.SignInAsync("admin");
        var linked = Unique("linked");
        var pending = Unique("pending");
        await CreateConfirmedUserAsync(host, linked);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddLoginAsync((await users.FindByEmailAsync(linked))!,
                new UserLoginInfo(TestExternalLoginHandler.SchemeName, "key-" + linked, "Test external provider"))).Succeeded);
            // Signed up with the provider earlier but never confirmed the address.
            var unconfirmed = new ApplicationUser { UserName = pending, Email = pending };
            Assert.True((await users.CreateAsync(unconfirmed)).Succeeded);
            Assert.True((await users.AddLoginAsync(unconfirmed,
                new UserLoginInfo(TestExternalLoginHandler.SchemeName, "key-" + pending, "Test external provider"))).Succeeded);
        }

        try
        {
            await SetModeAsync(administrator, RegistrationMode.Closed);
            using (var newcomer = CreateBrowser(host))
            {
                var email = Unique("google-newcomer");
                using var callback = await StartExternalSignInAsync(newcomer, email);
                Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
                Assert.Contains("Account/Login", callback.Headers.Location!.OriginalString, StringComparison.Ordinal);
                Assert.Contains("isn't accepting new accounts", WebUtility.HtmlDecode(await newcomer.GetPageAsync("Account/Login")), StringComparison.Ordinal);
                Assert.Null(await FindUserAsync(host, email));
            }

            using (var returning = CreateBrowser(host))
            {
                using var callback = await StartExternalSignInAsync(returning, linked);
                Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
                Assert.EndsWith("/wishlists", callback.Headers.Location!.OriginalString, StringComparison.Ordinal);
            }

            // An unconfirmed account this provider created can still finish signing up to get a new confirmation link.
            using (var unconfirmed = CreateBrowser(host))
            {
                using var callback = await StartExternalSignInAsync(unconfirmed, pending, emailVerified: false);
                Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
                var page = WebUtility.HtmlDecode(await callback.Content.ReadAsStringAsync());
                Assert.DoesNotContain("isn't accepting new accounts", page, StringComparison.Ordinal);
                Assert.Contains(pending, page, StringComparison.Ordinal);
            }

            await SetModeAsync(administrator, RegistrationMode.InviteOnly);
            using (var newcomer = CreateBrowser(host))
            {
                var email = Unique("google-uninvited");
                using var callback = await StartExternalSignInAsync(newcomer, email);
                Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
                Assert.Contains("has no pending invitation", WebUtility.HtmlDecode(await newcomer.GetPageAsync("Account/Login")), StringComparison.Ordinal);
                Assert.Null(await FindUserAsync(host, email));
            }
        }
        finally
        {
            await SetModeAsync(administrator, RegistrationMode.Open);
        }
    }

    private static string FinalStreamedRender(string html)
    {
        // Without a stream flush the whole document is already the final render.
        var streamed = html.LastIndexOf("<blazor-ssr>", StringComparison.Ordinal);
        return streamed >= 0 ? html[streamed..] : html;
    }

    private CapturedEmail[] MessagesTo(string recipient) =>
        [.. factory.Emails.Messages.Where(message => message.To == recipient)];

    private static Task SetModeAsync(OpenWishBrowser administrator, RegistrationMode mode) =>
        administrator.UseAsync<IAdministrationService>((admin, userId) => admin.SetRegistrationModeAsync(userId, mode));

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.test";

    private static OpenWishBrowser CreateBrowser(WebApplicationFactory<Program> host) =>
        new(host.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") }), host.Services);

    private static async Task<HttpResponseMessage> RegisterAsync(OpenWishBrowser browser, WebApplicationFactory<Program> host, string email)
    {
        var fields = OpenWishBrowser.FormFields(await browser.GetPageAsync("Account/Register"), "register");
        fields.Add(new("Input.Email", email));
        fields.Add(new("Input.Password", Password));
        fields.Add(new("Input.ConfirmPassword", Password));
        var response = await browser.Client.PostAsync("Account/Register", new FormUrlEncodedContent(fields));
        await host.Services.WaitForAccountEmailsAsync();
        return response;
    }

    private static async Task<ApplicationUser?> FindUserAsync(WebApplicationFactory<Program> host, string email)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
    }

    private static async Task CreateConfirmedUserAsync(WebApplicationFactory<Program> host, string email)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await users.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true }, Password)).Succeeded);
    }

    private static async Task<HttpResponseMessage> StartExternalSignInAsync(OpenWishBrowser browser, string email, bool emailVerified = true)
    {
        var loginPage = await browser.GetPageAsync("Account/Login?ReturnUrl=" + Uri.EscapeDataString("/wishlists"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "Account/PerformExternalLogin")
        {
            Content = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", OpenWishBrowser.AntiforgeryToken(loginPage)),
                new("provider", TestExternalLoginHandler.SchemeName),
                new("returnUrl", OpenWishBrowser.ExternalLoginReturnUrl(loginPage))
            ])
        };
        request.Headers.Add(TestExternalLoginHandler.ProviderKeyHeader, "key-" + email);
        request.Headers.Add(TestExternalLoginHandler.EmailHeader, email);
        request.Headers.Add(TestExternalLoginHandler.EmailVerifiedHeader, emailVerified ? "true" : "false");
        using var challenge = await browser.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        return await browser.Client.GetAsync(challenge.Headers.Location);
    }
}