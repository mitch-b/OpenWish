using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Web.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed partial class LanguageSelectionTests(OpenWishAppFactory factory)
{
    [Theory]
    [InlineData("uk", "uk", "Увійти")]
    [InlineData("en;q=0.2, uk-UA;q=0.8", "uk", "Увійти")]
    [InlineData("fr-FR, pl;q=0.5", "en", "Sign in")]
    [InlineData("uk;q=0, en;q=0.8", "en", "Sign in")]
    public async Task BrowserCultureSelectsTheInitialPage(string accepted, string language, string action)
    {
        using var browser = factory.CreateBrowser();
        browser.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(accepted);

        var page = WebUtility.HtmlDecode(await browser.GetPageAsync("/"));

        Assert.Contains($"<html lang=\"{language}\"", page, StringComparison.Ordinal);
        Assert.Contains($">{action}</span>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UkrainianConsentAndAccountSettingsLocalizeAppActions()
    {
        using var browser = factory.CreateBrowser();
        browser.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("uk-UA");
        await browser.SignInAsync("owner");
        var app = factory.CreateConnectedApp(OpenWishAppFactory.Studio);

        var consent = WebUtility.HtmlDecode(await browser.GetPageAsync(app.BuildAuthorizeUrl()));

        Assert.Contains("Під’єднати Studio Notebook", consent, StringComparison.Ordinal);
        Assert.Contains("Застосунок «Studio Notebook» не бачить", consent, StringComparison.Ordinal);
        Assert.Contains("Надати доступ до всіх списків бажань", consent, StringComparison.Ordinal);

        var settings = WebUtility.HtmlDecode(await browser.GetPageAsync("Account/Manage"));

        Assert.Contains("Імпорт і експорт списків бажань", settings, StringComparison.Ordinal);
        Assert.Contains("Двофакторна автентифікація", settings, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingsPaneGroupsAccountAndLanguageAndMarksAccountPages()
    {
        using var browser = factory.CreateBrowser();
        var signedOut = WebUtility.HtmlDecode(await browser.GetPageAsync("/"));
        var signedOutPane = SettingsPane().Match(signedOut);

        Assert.True(signedOutPane.Success);
        Assert.DoesNotContain(" open", signedOutPane.Groups["attributes"].Value, StringComparison.Ordinal);
        Assert.Contains("data-language-switcher", signedOutPane.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("Account/Logout", signedOutPane.Value, StringComparison.Ordinal);

        await browser.SignInAsync("owner");
        var home = WebUtility.HtmlDecode(await browser.GetPageAsync("/"));
        var homePane = SettingsPane().Match(home);
        var account = WebUtility.HtmlDecode(await browser.GetPageAsync("Account/Manage"));
        var accountPane = SettingsPane().Match(account);

        Assert.True(homePane.Success);
        Assert.DoesNotContain(" open", homePane.Groups["attributes"].Value, StringComparison.Ordinal);
        Assert.Contains("href=\"Account/Manage\"", homePane.Value, StringComparison.Ordinal);
        Assert.Contains("action=\"Account/Logout\"", homePane.Value, StringComparison.Ordinal);
        Assert.Contains("data-language-switcher", homePane.Value, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(home, "action=\"Account/Logout\""));
        Assert.True(accountPane.Success);
        Assert.DoesNotContain(" open", accountPane.Groups["attributes"].Value, StringComparison.Ordinal);
        Assert.Contains("settings-summary active", accountPane.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("settings-summary active", homePane.Value, StringComparison.Ordinal);
        Assert.Matches(@"class=""settings-summary-title""[^>]*>AlexDemo</span>", homePane.Value);
        Assert.Matches(@"class=""settings-summary-email""[^>]*>playwright-owner@openwish\.local</span>", homePane.Value);
    }

    [GeneratedRegex(@"<details class=""settings-pane""(?<attributes>[^>]*)>.*?</details>", RegexOptions.Singleline)]
    private static partial Regex SettingsPane();

    [Fact]
    public async Task ExplicitLanguageOverridesTheBrowserAndRejectsAnUnsafeRedirect()
    {
        using var browser = factory.CreateBrowser();
        browser.Client.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("uk-UA"));
        var page = await browser.GetPageAsync("/?view=gift-ideas");
        var token = TokenField().Match(page);
        Assert.True(token.Success);

        using var request = new HttpRequestMessage(HttpMethod.Post, "language")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value),
                ["culture"] = "en-US",
                ["returnUrl"] = "//example.test/"
            })
        };

        using var response = await browser.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);

        page = await browser.GetPageAsync("/?view=gift-ideas");
        Assert.Contains("<html lang=\"en\"", page, StringComparison.Ordinal);
        Assert.Contains(">Sign in</span>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangingLanguageRequiresAnAntiforgeryToken()
    {
        using var browser = factory.CreateBrowser();
        using var response = await browser.Client.PostAsync("language",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["culture"] = "uk-UA" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task RegistrationSendsConfirmationInTheBrowserLanguage()
    {
        await using var isolated = factory.WithWebHostBuilder(_ => { });
        using var browser = new OpenWishBrowser(isolated.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost/")
        }));
        browser.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("uk-UA");
        var page = await browser.GetPageAsync("Account/Register");
        var token = TokenField().Match(page);
        Assert.True(token.Success);
        var email = $"ukrainian-{Guid.NewGuid():N}@example.test";

        using var response = await browser.Client.PostAsync("Account/Register",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "register",
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value),
                ["Input.Email"] = email,
                ["Input.Password"] = "OpenWish-Integration-42!",
                ["Input.ConfirmPassword"] = "OpenWish-Integration-42!"
            }));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var outbox = isolated.Services.GetRequiredService<AccountEmailOutbox>();
        for (var wait = 0; outbox.PendingCount > 0 && wait < 1000; wait++)
        {
            await Task.Delay(10);
        }

        var confirmation = Assert.Single(factory.Emails.Messages, message => message.To == email);
        Assert.Equal("Підтвердьте свою електронну адресу", confirmation.Subject);
        Assert.Contains("<html lang=\"uk\">", confirmation.Body, StringComparison.Ordinal);
        Assert.Contains("/Account/ConfirmEmail?", confirmation.Body, StringComparison.Ordinal);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenField();
}