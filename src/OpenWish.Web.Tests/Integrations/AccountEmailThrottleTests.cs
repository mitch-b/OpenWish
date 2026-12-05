using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using OpenWish.Web.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed partial class AccountEmailThrottleTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task AccountMail_UsesSharedRecipientQuotaAndGenericResponses()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var browser = CreateBrowser(host);
        const string register = "Account/Register";
        const string resend = "Account/ResendEmailConfirmation";
        const string forgot = "Account/ForgotPassword";
        var recipient = $"throttle-{Guid.NewGuid():N}@example.test";
        var confirmed = $"confirmed-{Guid.NewGuid():N}@example.test";
        var missing = $"missing-{Guid.NewGuid():N}@example.test";

        using var registration = await SubmitAsync(browser, register, "register", recipient);
        Assert.Equal(HttpStatusCode.Redirect, registration.StatusCode);
        var registrationMessage = Assert.Single(MessagesTo(recipient));
        using var duplicate = await SubmitAsync(browser, register, "register", recipient);
        Assert.Equal(registration.StatusCode, duplicate.StatusCode);
        Assert.Equal(registration.Headers.Location, duplicate.Headers.Location);
        Assert.Single(MessagesTo(recipient));
        Assert.Contains("Check your email", await browser.GetPageAsync($"Account/RegisterConfirmation?email={missing}"));

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await SubmitAsync(browser, resend, "resend-email-confirmation", recipient.ToUpperInvariant());
            await AssertGenericResendAsync(response);
        }
        Assert.Equal(3, MessagesTo(recipient).Length);

        using var secondBrowser = CreateBrowser(host);
        using var secondRegistration = await SubmitAsync(secondBrowser, register, "register", confirmed);
        Assert.Equal(HttpStatusCode.Redirect, secondRegistration.StatusCode);
        await ConfirmAsync(browser, Assert.Single(MessagesTo(confirmed)));

        using var confirmedResend = await SubmitAsync(browser, resend, "resend-email-confirmation", confirmed);
        using var unknownResend = await SubmitAsync(browser, resend, "resend-email-confirmation", missing);
        await AssertGenericResendAsync(confirmedResend);
        await AssertGenericResendAsync(unknownResend);
        Assert.Single(MessagesTo(confirmed));
        Assert.Empty(MessagesTo(missing));

        await ConfirmAsync(browser, registrationMessage);
        using var successfulReset = await SubmitAsync(browser, forgot, "forgot-password", confirmed);
        using var suppressedReset = await SubmitAsync(browser, forgot, "forgot-password", recipient);
        Assert.Equal(HttpStatusCode.Redirect, successfulReset.StatusCode);
        Assert.Equal(successfulReset.StatusCode, suppressedReset.StatusCode);
        Assert.Equal(successfulReset.Headers.Location, suppressedReset.Headers.Location);
        Assert.Single(MessagesTo(confirmed), message => message.Body.Contains("Account/ResetPassword", StringComparison.Ordinal));
        Assert.Equal(3, MessagesTo(recipient).Length);
    }

    [Fact]
    public async Task AccountEmailSubmissions_ShareAnIpLimitAndAllowNavigation()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var browser = CreateBrowser(host);
        var routes = new[]
        {
            (Path: "Account/Register", Form: "register", Status: HttpStatusCode.Redirect),
            (Path: "Account/ForgotPassword", Form: "forgot-password", Status: HttpStatusCode.Redirect),
            (Path: "Account/ResendEmailConfirmation", Form: "resend-email-confirmation", Status: HttpStatusCode.OK)
        };

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var route = routes[attempt % routes.Length];
            using var response = await SubmitAsync(browser, route.Path, route.Form, $"ip-limit-{Guid.NewGuid():N}@example.test");
            Assert.Equal(route.Status, response.StatusCode);
        }

        using var otherBrowser = CreateBrowser(host);
        foreach (var route in routes)
        {
            using var response = await SubmitAsync(otherBrowser, route.Path, route.Form, $"limited-{Guid.NewGuid():N}@example.test");
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        }
    }

    [Fact]
    public void SendLimits_NormalizeRecipientsAndRecoverAfterOneHour()
    {
        var clock = new TestClock();
        var throttle = new AccountEmailThrottle(clock);
        Assert.True(throttle.TryAcquire("Person@example.test"));
        Assert.True(throttle.TryAcquire(" PERSON@example.test "));
        Assert.True(throttle.TryAcquire("person@EXAMPLE.TEST"));
        Assert.False(throttle.TryAcquire("person@example.test"));

        for (var recipient = 0; recipient < 27; recipient++)
        {
            Assert.True(throttle.TryAcquire($"other-{recipient}@example.test"));
        }

        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.False(throttle.TryAcquire("new@example.test"));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(throttle.TryAcquire("person@example.test"));
        Assert.True(throttle.TryAcquire("new@example.test"));
    }

    private CapturedEmail[] MessagesTo(string recipient) =>
        factory.Emails.Messages.Where(message => message.To == recipient).ToArray();

    private static OpenWishBrowser CreateBrowser(WebApplicationFactory<Program> host) =>
        new(host.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") }));

    private static async Task<HttpResponseMessage> SubmitAsync(OpenWishBrowser browser, string path, string form, string email)
    {
        var fields = OpenWishBrowser.FormFields(await browser.GetPageAsync(path), form);
        fields.Add(new("Input.Email", email));
        if (form == "register")
        {
            const string password = "OpenWish-Test-42!";
            fields.Add(new("Input.Password", password));
            fields.Add(new("Input.ConfirmPassword", password));
        }

        return await browser.Client.PostAsync(path, new FormUrlEncodedContent(fields));
    }

    private static async Task AssertGenericResendAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Verification email sent", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task ConfirmAsync(OpenWishBrowser browser, CapturedEmail message)
    {
        var link = ConfirmationLink().Match(message.Body);
        Assert.True(link.Success);
        var url = new Uri(WebUtility.HtmlDecode(link.Groups[1].Value));
        Assert.Contains("Your email is confirmed", await browser.GetPageAsync(url.PathAndQuery));
    }

    [GeneratedRegex("href=\"([^\"]+/Account/ConfirmEmail\\?[^\"]+)\"")]
    private static partial Regex ConfirmationLink();

    private sealed class TestClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan amount) => _timestamp += amount.Ticks;
    }
}