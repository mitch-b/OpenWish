using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Data.Entities;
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

        var before = await FindUserAsync(host, email);
        Assert.False(before.EmailConfirmed);
        Assert.NotNull(before.PasswordHash);

        using var victim = CreateBrowser(host);
        var page = await ReadPageAsync(await StartExternalSignInAsync(victim, email, verified: true));
        Assert.True(page.Contains("value=\"linkExisting\""));
        Assert.True(page.Contains("never confirmed"));

        using var linked = await PostFormAsync(victim, page, "linkExisting", new("LinkExisting.Email", email));
        Assert.Equal(HttpStatusCode.Redirect, linked.StatusCode);
        Assert.Equal(ReturnUrl, Location(linked));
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

    private static string Location(HttpResponseMessage response) =>
        new Uri(new Uri("https://localhost/"), response.Headers.Location!).PathAndQuery;

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.test";

    private static string ProviderKey(string email) => "key-" + email;

    private static OpenWishBrowser CreateBrowser(WebApplicationFactory<Program> host) =>
        new(host.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") }));

    private static async Task<ApplicationUser> FindUserAsync(WebApplicationFactory<Program> host, string email)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.FindByEmailAsync(email))!;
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
    private static async Task<HttpResponseMessage> StartExternalSignInAsync(OpenWishBrowser browser, string email, bool verified)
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
        request.Headers.Add(TestExternalLoginHandler.ProviderKeyHeader, ProviderKey(email));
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