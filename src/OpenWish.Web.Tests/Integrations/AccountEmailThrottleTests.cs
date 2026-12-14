using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWish.Data.Entities;
using OpenWish.Web.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed partial class AccountEmailThrottleTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task AccountMail_UsesSharedRecipientQuotaAndGenericResponses()
    {
        await using var host = WithSourceLimit(50);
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

        using (var response = await SubmitAsync(browser, resend, "resend-email-confirmation", recipient.ToUpperInvariant()))
        {
            await AssertGenericResendAsync(response);
        }

        using (var response = await SubmitAsync(browser, resend, "resend-email-confirmation", recipient.ToUpperInvariant()))
        {
            await AssertLimitReachedAsync(response);
        }
        Assert.Equal(2, MessagesTo(recipient).Length);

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
        using var unknownReset = await SubmitAsync(browser, forgot, "forgot-password", missing);
        using var limitedReset = await SubmitAsync(browser, forgot, "forgot-password", recipient);
        Assert.Equal(HttpStatusCode.Redirect, successfulReset.StatusCode);
        Assert.Equal(successfulReset.StatusCode, unknownReset.StatusCode);
        Assert.Equal(successfulReset.Headers.Location, unknownReset.Headers.Location);
        await AssertLimitReachedAsync(limitedReset);
        Assert.Single(MessagesTo(confirmed), message => message.Body.Contains("Account/ResetPassword", StringComparison.Ordinal));
        Assert.Empty(MessagesTo(missing));
        Assert.Equal(2, MessagesTo(recipient).Length);
    }

    [Fact]
    public async Task Registration_RespondsBeforeTheConfirmationEmailIsDelivered()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var browser = CreateBrowser(host);
        var recipient = $"slow-mail-{Guid.NewGuid():N}@example.test";
        var delivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Emails.DeliveryGate = delivery.Task;
        try
        {
            using var response = await PostFormAsync(browser, "Account/Register", "register", recipient)
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Empty(MessagesTo(recipient));
        }
        finally
        {
            factory.Emails.DeliveryGate = Task.CompletedTask;
            delivery.SetResult();
        }

        await browser.WaitForAccountEmailsAsync();
        Assert.Single(MessagesTo(recipient));
    }

    [Fact]
    public async Task RecoveryRequests_UseTheQuotaWhetherOrNotTheAddressHasAnAccount()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var browser = CreateBrowser(host);
        var address = $"unregistered-{Guid.NewGuid():N}@example.test";

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var reset = await SubmitAsync(browser, "Account/ForgotPassword", "forgot-password", address);
            Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);
        }

        using var registration = await SubmitAsync(browser, "Account/Register", "register", address);
        await AssertLimitReachedAsync(registration);
        Assert.Empty(MessagesTo(address));
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Null(await users.FindByEmailAsync(address));
    }

    [Fact]
    public async Task AccountMail_RefusesARetryableRequestOnceASourceReachesItsLimit()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var browser = CreateBrowser(host);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var earlier = await SubmitAsync(browser, "Account/ForgotPassword", "forgot-password", $"source-{Guid.NewGuid():N}@example.test");
            Assert.Equal(HttpStatusCode.Redirect, earlier.StatusCode);
        }

        var registered = $"source-limited-{Guid.NewGuid():N}@example.test";
        using var registration = await SubmitAsync(browser, "Account/Register", "register", registered);
        using var resend = await SubmitAsync(browser, "Account/ResendEmailConfirmation", "resend-email-confirmation", registered);
        using var reset = await SubmitAsync(browser, "Account/ForgotPassword", "forgot-password", registered);
        await AssertLimitReachedAsync(registration);
        await AssertLimitReachedAsync(resend);
        await AssertLimitReachedAsync(reset);
        Assert.Empty(MessagesTo(registered));
    }

    [Fact]
    public async Task Registration_ThatFailsValidationDoesNotUseTheQuota()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var browser = CreateBrowser(host);
        var address = $"weak-password-{Guid.NewGuid():N}@example.test";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var rejected = await SubmitAsync(browser, "Account/Register", "register", address, "abcdefgh");
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
            Assert.DoesNotContain("send another account email right now", WebUtility.HtmlDecode(await rejected.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        }

        using var registration = await SubmitAsync(browser, "Account/Register", "register", address);
        Assert.Equal(HttpStatusCode.Redirect, registration.StatusCode);
        Assert.Single(MessagesTo(address));
    }

    [Fact]
    public async Task AccountEmailSubmissions_ShareAnIpLimitAndAllowNavigation()
    {
        await using var host = WithSourceLimit(50);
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
        var throttle = new AccountEmailThrottle(clock, new() { HourlyLimit = 30, HourlyLimitPerSource = 30 });
        var source = IPAddress.Parse("203.0.113.10");
        Assert.True(throttle.TryAcquire("Person@example.test", source));
        Assert.True(throttle.TryAcquire(" PERSON@example.test ", source));
        Assert.True(throttle.TryAcquire("person@EXAMPLE.TEST", source));
        Assert.False(throttle.TryAcquire("person@example.test", source));
        Assert.False(throttle.TryAcquire("Someone Else <person@example.test>", IPAddress.Parse("203.0.113.11")));

        for (var recipient = 0; recipient < 27; recipient++)
        {
            Assert.True(throttle.TryAcquire($"other-{recipient}@example.test", source));
        }

        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.False(throttle.TryAcquire("new@example.test", IPAddress.Parse("198.51.100.1")));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(throttle.TryAcquire("person@example.test", source));
        Assert.True(throttle.TryAcquire("new@example.test", source));
    }

    [Fact]
    public void SendLimits_StopOneSourceFromUsingTheInstanceLimit()
    {
        var throttle = new AccountEmailThrottle(new TestClock(), new() { HourlyLimit = 50, HourlyLimitPerSource = 10 });
        var attacker = IPAddress.Parse("203.0.113.10");
        for (var recipient = 0; recipient < 10; recipient++)
        {
            Assert.True(throttle.TryAcquire($"throwaway-{recipient}@example.test", attacker));
        }

        Assert.False(throttle.TryAcquire("throwaway-next@example.test", attacker));
        Assert.False(throttle.TryAcquire("throwaway-mapped@example.test", attacker.MapToIPv6()));
        Assert.True(throttle.TryAcquire("person@example.test", IPAddress.Parse("198.51.100.7")));
    }

    [Fact]
    public void SendLimits_GroupIpv6ClientsByNetwork()
    {
        var throttle = new AccountEmailThrottle(new TestClock(), new() { HourlyLimitPerSource = 2 });
        Assert.True(throttle.TryAcquire("one@example.test", IPAddress.Parse("2001:db8:1:2::1")));
        Assert.True(throttle.TryAcquire("two@example.test", IPAddress.Parse("2001:db8:1:2:ffff::9")));
        Assert.False(throttle.TryAcquire("three@example.test", IPAddress.Parse("2001:db8:1:2:abcd::5")));
        Assert.True(throttle.TryAcquire("four@example.test", IPAddress.Parse("2001:db8:1:3::1")));
    }

    [Fact]
    public void SendLimits_WarnOnceWhenTheInstanceLimitIsReached()
    {
        var clock = new TestClock();
        var logger = new RecordingLogger();
        var throttle = new AccountEmailThrottle(clock, new() { HourlyLimit = 2, HourlyLimitPerSource = 2 }, logger);
        Assert.True(throttle.TryAcquire("one@example.test", IPAddress.Parse("203.0.113.1")));
        Assert.True(throttle.TryAcquire("two@example.test", IPAddress.Parse("203.0.113.2")));
        Assert.Empty(logger.Warnings);

        Assert.False(throttle.TryAcquire("three@example.test", IPAddress.Parse("203.0.113.3")));
        Assert.False(throttle.TryAcquire("four@example.test", IPAddress.Parse("203.0.113.4")));
        Assert.Single(logger.Warnings);

        clock.Advance(TimeSpan.FromHours(1));
        Assert.True(throttle.TryAcquire("five@example.test", IPAddress.Parse("203.0.113.5")));
        Assert.True(throttle.TryAcquire("six@example.test", IPAddress.Parse("203.0.113.6")));
        Assert.False(throttle.TryAcquire("seven@example.test", IPAddress.Parse("203.0.113.7")));
        Assert.Equal(2, logger.Warnings.Count);
    }

    [Fact]
    public void ReleasedReservations_ReturnTheirQuota()
    {
        var throttle = new AccountEmailThrottle(new TestClock(), new() { HourlyLimitPerSource = 1 });
        var source = IPAddress.Parse("203.0.113.10");
        var reservation = Assert.IsType<AccountEmailThrottle.Reservation>(throttle.TryReserve("one@example.test", source));
        Assert.Null(throttle.TryReserve("two@example.test", source));

        reservation.Release();
        reservation.Release();
        Assert.True(throttle.TryAcquire("two@example.test", source));
        Assert.False(throttle.TryAcquire("three@example.test", source));
    }

    [Fact]
    public void Admission_RefusesWhenTheQueueIsFullAndFreesUnusedSpace()
    {
        var throttle = new AccountEmailThrottle(new TestClock(), new() { HourlyLimit = 500, HourlyLimitPerSource = 500 });
        var outbox = new AccountEmailOutbox(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            throttle,
            NullLogger<AccountEmailOutbox>.Instance);
        var source = IPAddress.Parse("203.0.113.10");
        var tickets = Enumerable.Range(0, AccountEmailOutbox.Capacity)
            .Select(index => Assert.IsType<AccountEmailTicket>(outbox.TryAdmit($"queued-{index}@example.test", source)))
            .ToList();

        Assert.Null(outbox.TryAdmit("refused@example.test", source));
        tickets[0].Send(_ => Task.CompletedTask);
        tickets[1].Dispose();
        tickets[2].Cancel();
        Assert.Equal(AccountEmailOutbox.Capacity - 2, outbox.PendingCount);
        Assert.NotNull(outbox.TryAdmit("admitted@example.test", source));
    }

    private WebApplicationFactory<Program> WithSourceLimit(int limit) =>
        factory.WithWebHostBuilder(builder =>
            builder.UseSetting("OpenWishSettings:AccountEmails:HourlyLimitPerSource", limit.ToString(CultureInfo.InvariantCulture)));

    private CapturedEmail[] MessagesTo(string recipient) =>
        factory.Emails.Messages.Where(message => message.To == recipient).ToArray();

    private static AccountBrowser CreateBrowser(WebApplicationFactory<Program> host) =>
        new(new(host.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost/") }), host.Services),
            host.Services);

    private static async Task<HttpResponseMessage> SubmitAsync(AccountBrowser browser, string path, string form, string email, string password = "OpenWish-Test-42!")
    {
        var response = await PostFormAsync(browser, path, form, email, password);
        await browser.WaitForAccountEmailsAsync();
        return response;
    }

    private static async Task<HttpResponseMessage> PostFormAsync(AccountBrowser browser, string path, string form, string email, string password = "OpenWish-Test-42!")
    {
        var fields = OpenWishBrowser.FormFields(await browser.GetPageAsync(path), form);
        fields.Add(new("Input.Email", email));
        if (form == "register")
        {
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

    private static async Task AssertLimitReachedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadAsStringAsync();
        Assert.Contains("send another account email right now", WebUtility.HtmlDecode(page), StringComparison.Ordinal);
        Assert.DoesNotContain("Verification email sent", page, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task ConfirmAsync(AccountBrowser browser, CapturedEmail message)
    {
        var link = ConfirmationLink().Match(message.Body);
        Assert.True(link.Success);
        var url = new Uri(WebUtility.HtmlDecode(link.Groups[1].Value));
        Assert.Contains("Your email is confirmed", await browser.GetPageAsync(url.PathAndQuery));
    }

    [GeneratedRegex("href=\"([^\"]+/Account/ConfirmEmail\\?[^\"]+)\"")]
    private static partial Regex ConfirmationLink();

    private sealed class AccountBrowser(OpenWishBrowser browser, IServiceProvider services) : IDisposable
    {
        public HttpClient Client => browser.Client;

        public Task<string> GetPageAsync(string path) => browser.GetPageAsync(path);

        public Task WaitForAccountEmailsAsync() => services.WaitForAccountEmailsAsync();

        public void Dispose() => browser.Dispose();
    }

    private sealed class RecordingLogger : ILogger<AccountEmailThrottle>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan amount) => _timestamp += amount.Ticks;
    }
}