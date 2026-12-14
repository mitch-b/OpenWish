using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Application.Services;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(GuestEventIntegrationCollection.Name)]
public sealed partial class GuestEventAccessTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task FailedGuestMail_IsVisibleAndRecoverableByResending()
    {
        using var owner = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var evt = await CreateEventAsync(owner);
        var email = $"mail-failure-{Guid.NewGuid():N}@example.test";
        factory.Emails.FailGuestDelivery = true;
        try
        {
            var failed = await Assert.ThrowsAsync<HttpRequestException>(() => Invitations(owner, (invitations, userId) =>
                invitations.InviteByEmailToEventByPublicIdAsync(evt.PublicId, userId, email)));
            Assert.Contains("could not be delivered", failed.Message, StringComparison.Ordinal);
        }
        finally
        {
            factory.Emails.FailGuestDelivery = false;
        }
        var invitation = Assert.Single(await Invitations(owner, (invitations, userId) => invitations.GetEventInvitationsByPublicIdAsync(evt.PublicId, userId)));
        Assert.True(invitation.HasGuestAccess);
        Assert.Null(invitation.GuestEmailSentOn);
        await Invitations(owner, (invitations, userId) => invitations.SendGuestAccessAsync(evt.PublicId, invitation.PublicId, userId));
        using var guest = factory.CreateBrowser();
        await ConnectAsync(guest, TokenFor(email));
        Assert.Contains("Your name for the group", await guest.GetPageAsync("guest"));
    }

    [Fact]
    public async Task Guests_AcceptAndOpenOnlyTheirOwnMatchWithoutAnAccount()
    {
        using var owner = factory.CreateBrowser();
        using var guest = factory.CreateBrowser();
        using var otherGuest = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var evt = await CreateEventAsync(owner);
        var (invite, firstToken) = await InviteAsync(owner, evt, $"guest-{Guid.NewGuid():N}@example.test");
        var (otherInvite, otherToken) = await InviteAsync(owner, evt, $"other-{Guid.NewGuid():N}@example.test");

        // Following a mail-scanner GET does not redeem, accept, or open anything.
        var landing = await guest.GetPageAsync($"guest#access={firstToken}");
        Assert.DoesNotContain(firstToken, landing);
        await using (var context = OpenContext())
        {
            var stored = await context.EventUsers.SingleAsync(p => p.PublicId == invite.PublicId);
            Assert.Equal("Pending", stored.Status);
            Assert.Equal(GuestEventService.HashToken(firstToken), stored.GuestTokenHash);
            Assert.NotEqual(firstToken, stored.GuestTokenHash);
        }
        Assert.Equal(HttpStatusCode.BadRequest,
            (await guest.Client.PostAsync("guest/access", new FormUrlEncodedContent([new("token", firstToken)]))).StatusCode);
        var connected = await ConnectAsync(guest, firstToken);
        var cookie = connected.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("OpenWish.EventGuest=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/guest", cookie, StringComparison.OrdinalIgnoreCase);
        using (var forcedCookieApi = factory.CreateApiClient())
        {
            forcedCookieApi.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
            Assert.Equal(HttpStatusCode.Unauthorized, (await forcedCookieApi.GetAsync("api/portability/wishlists.json")).StatusCode);
        }
        var accepted = await PostFormAsync(guest, "guest/respond",
            new("displayName", "Morgan <Guest>"), new("response", "accept"));
        Assert.Equal("/guest?accepted=true", accepted.Headers.Location!.OriginalString);
        await ConnectAsync(otherGuest, otherToken);
        await PostFormAsync(otherGuest, "guest/respond", new("displayName", "Robin Guest"), new("response", "accept"));

        await DrawAsync(owner, evt);
        var freshToken = TokenFor(invite.InviteeEmail!);
        Assert.NotEqual(firstToken, freshToken);
        Assert.Contains("unavailable", await guest.GetPageAsync("guest"));
        await ConnectAsync(guest, freshToken);
        await ConnectAsync(otherGuest, TokenFor(otherInvite.InviteeEmail!));

        string assignmentPublicId;
        string otherAssignmentPublicId;
        string recipientName;
        await using (var context = OpenContext())
        {
            var assignment = await context.GiftExchanges.Include(g => g.GiverParticipant).Include(g => g.Receiver)
                .Include(g => g.ReceiverParticipant)
                .SingleAsync(g => g.GiverParticipant!.PublicId == invite.PublicId);
            assignmentPublicId = assignment.PublicId;
            recipientName = assignment.Receiver?.UserName ?? assignment.ReceiverParticipant!.GuestDisplayName!;
            otherAssignmentPublicId = await context.GiftExchanges.Where(g => g.GiverParticipant!.PublicId == otherInvite.PublicId)
                .Select(g => g.PublicId).SingleAsync();
            Assert.Null(assignment.MatchOpenedOn);
        }
        var unopened = await guest.GetPageAsync("guest");
        Assert.Contains("Open my gift", unopened);
        Assert.DoesNotContain("guest-match-name", unopened);
        Assert.DoesNotContain(invite.InviteeEmail!, unopened);
        Assert.DoesNotContain(otherInvite.InviteeEmail!, unopened);
        var wrong = await PostFormAsync(guest, "guest/open", new KeyValuePair<string, string>("assignmentPublicId", otherAssignmentPublicId));
        Assert.Equal("/guest?error=changed", wrong.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await guest.Client.PostAsync("guest/open", new FormUrlEncodedContent([new("assignmentPublicId", assignmentPublicId)]))).StatusCode);
        await PostFormAsync(guest, "guest/open", new KeyValuePair<string, string>("assignmentPublicId", assignmentPublicId));
        var opened = await guest.GetPageAsync("guest");
        Assert.Contains(WebUtility.HtmlEncode(recipientName), opened);
        Assert.DoesNotContain("Open my gift", opened);
        Assert.DoesNotContain("Open my gift", await guest.GetPageAsync("guest"));
        using var secondDevice = factory.CreateBrowser();
        await ConnectAsync(secondDevice, freshToken);
        Assert.DoesNotContain("Open my gift", await secondDevice.GetPageAsync("guest"));

        foreach (var endpoint in new[]
        {
            $"api/events/{evt.PublicId}/calendar.ics", "api/birthdays/calendar.ics", "api/portability/wishlists.json"
        })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await guest.Client.GetAsync(endpoint)).StatusCode);
        }
        var guestPage = await guest.Client.GetAsync("guest");
        Assert.True(guestPage.Headers.CacheControl!.NoStore);
        Assert.Equal("no-referrer", guestPage.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("noindex, nofollow", guestPage.Headers.GetValues("X-Robots-Tag").Single());
        evt.UseGiftBoxReveal = false;
        await UpdateAsync(owner, evt);
        Assert.DoesNotContain("Open my gift", await otherGuest.GetPageAsync("guest"));
        evt.UseGiftBoxReveal = true;
        await UpdateAsync(owner, evt);
        Assert.Contains("Open my gift", await otherGuest.GetPageAsync("guest"));
    }

    [Fact]
    public async Task GuestAccess_IsRevocableExpiresAndCannotSurviveDisablingOrResetting()
    {
        using var owner = factory.CreateBrowser();
        using var guest = factory.CreateBrowser();
        using var outsider = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        await outsider.SignInAsync("friend");
        var evt = await CreateEventAsync(owner);
        var (invite, token) = await InviteAsync(owner, evt, $"revoke-{Guid.NewGuid():N}@example.test");
        await ConnectAsync(guest, token);
        await PostFormAsync(guest, "guest/respond", new("displayName", "Guest name"), new("response", "accept"));
        Task<bool> revoke(OpenWishBrowser browser) =>
            Invitations(browser, (invitations, userId) => invitations.RevokeGuestAccessAsync(evt.PublicId, invite.PublicId, userId));
        Task<bool> send() => Invitations(owner, (invitations, userId) => invitations.SendGuestAccessAsync(evt.PublicId, invite.PublicId, userId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => revoke(outsider));
        await revoke(owner);
        Assert.Contains("unavailable", await guest.GetPageAsync("guest"));
        await ConnectAsync(guest, token, succeeds: false);
        await send();
        var newToken = TokenFor(invite.InviteeEmail!);
        await ConnectAsync(guest, newToken);

        evt.AllowGuestParticipants = null;
        await UpdateAsync(owner, evt);
        Assert.True((await Events(owner, (events, userId) => events.GetEventByPublicIdAsync(evt.PublicId, userId))).AllowGuestParticipants);
        var copy = await Events(owner, (events, userId) => events.RunEventAgainByPublicIdAsync(evt.PublicId,
            new RunEventAgainRequest { Name = "Guest event again", Date = DateTimeOffset.UtcNow.AddDays(45) }, userId));
        Assert.True(copy.AllowGuestParticipants);
        evt.AllowGuestParticipants = false;
        await UpdateAsync(owner, evt);
        Assert.Contains("unavailable", await guest.GetPageAsync("guest"));
        evt.AllowGuestParticipants = true;
        await UpdateAsync(owner, evt);
        await ConnectAsync(guest, newToken, succeeds: false);
        await send();
        await ConnectAsync(guest, TokenFor(invite.InviteeEmail!));

        await using (var context = OpenContext())
        {
            var participant = await context.EventUsers.SingleAsync(p => p.PublicId == invite.PublicId);
            participant.GuestAccessExpiresOn = DateTimeOffset.UtcNow.AddMinutes(-1);
            await context.SaveChangesAsync();
        }
        Assert.Contains("unavailable", await guest.GetPageAsync("guest"));
        await ConnectAsync(guest, TokenFor(invite.InviteeEmail!), succeeds: false);
        await DrawAsync(owner, evt);
        await ConnectAsync(guest, TokenFor(invite.InviteeEmail!));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Invitations(owner, (invitations, userId) => invitations.RemoveGuestParticipantAsync(evt.PublicId, invite.PublicId, userId)));
        await Exchange(owner, (exchange, userId) => exchange.ResetGiftExchangeByPublicIdAsync(evt.PublicId, userId));
        Assert.Contains("unavailable", await guest.GetPageAsync("guest"));
    }

    [Fact]
    public async Task GuestResponse_ValidatesNameDeclinesSafelyAndVerifiedAccountClaimPreservesTheMatch()
    {
        using var owner = factory.CreateBrowser();
        using var guest = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var evt = await CreateEventAsync(owner);
        var (invite, token) = await InviteAsync(owner, evt, $"claim-{Guid.NewGuid():N}@example.test");
        await ConnectAsync(guest, token);
        var invalid = await PostFormAsync(guest, "guest/respond", new("displayName", " "), new("response", "accept"));
        Assert.Equal("/guest?error=name", invalid.Headers.Location!.OriginalString);
        var emailName = await PostFormAsync(guest, "guest/respond", new("displayName", invite.InviteeEmail!), new("response", "accept"));
        Assert.Equal("/guest?error=name", emailName.Headers.Location!.OriginalString);
        await PostFormAsync(guest, "guest/respond", new("displayName", "Guest person"), new("response", "accept"));
        await DrawAsync(owner, evt);
        var freshToken = TokenFor(invite.InviteeEmail!);
        await ConnectAsync(guest, freshToken);
        string assignmentPublicId;
        await using (var context = OpenContext())
        {
            assignmentPublicId = await context.GiftExchanges.Where(g => g.GiverParticipant!.PublicId == invite.PublicId)
                .Select(g => g.PublicId).SingleAsync();
            context.Users.Add(new ApplicationUser
            {
                Id = "claim-" + invite.PublicId,
                UserName = "Claimed guest",
                Email = invite.InviteeEmail,
                NormalizedEmail = invite.InviteeEmail!.ToUpperInvariant(),
                EmailConfirmed = false
            });
            await context.SaveChangesAsync();
        }
        await PostFormAsync(guest, "guest/open", new KeyValuePair<string, string>("assignmentPublicId", assignmentPublicId));
        var registration = await PostFormAsync(guest, "guest/account");
        Assert.StartsWith("/Account/Register?email=", registration.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Contains("ReturnUrl=", registration.Headers.Location.OriginalString);
        using var scope = factory.Services.CreateScope();
        var invitations = scope.ServiceProvider.GetRequiredService<IEventInvitationService>();
        var exchange = scope.ServiceProvider.GetRequiredService<IGiftExchangeService>();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            invitations.ClaimEventInvitationByEmailAsync(evt.PublicId, "claim-" + invite.PublicId, invite.InviteeEmail));
        evt.AllowGuestParticipants = false;
        await UpdateAsync(owner, evt);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            invitations.ClaimEventInvitationByEmailAsync(evt.PublicId, "claim-" + invite.PublicId, invite.InviteeEmail));
        await using (var context = OpenContext())
        {
            var user = await context.Users.SingleAsync(u => u.Id == "claim-" + invite.PublicId);
            user.EmailConfirmed = true;
            await context.SaveChangesAsync();
        }
        var claimed = await invitations.ClaimEventInvitationByEmailAsync(evt.PublicId, "claim-" + invite.PublicId, invite.InviteeEmail);
        Assert.True(claimed!.IsAccepted);
        var accountMatch = await exchange.GetMyGiftExchangeByPublicIdAsync(evt.PublicId, "claim-" + invite.PublicId);
        Assert.Equal(assignmentPublicId, accountMatch!.PublicId);
        Assert.NotNull(accountMatch.MatchOpenedOn);
        await ConnectAsync(guest, freshToken, succeeds: false);
        Assert.Contains("unavailable", await guest.GetPageAsync("guest"));

        var declineEvt = await CreateEventAsync(owner);
        var (_, declineToken) = await InviteAsync(owner, declineEvt, $"decline-{Guid.NewGuid():N}@example.test");
        using var decliningGuest = factory.CreateBrowser();
        await ConnectAsync(decliningGuest, declineToken);
        var declined = await PostFormAsync(decliningGuest, "guest/respond", new KeyValuePair<string, string>("response", "decline"));
        Assert.Equal("/guest?declined=true", declined.Headers.Location!.OriginalString);
        await ConnectAsync(decliningGuest, declineToken, succeeds: false);
        var (removed, removedToken) = await InviteAsync(owner, declineEvt, $"remove-{Guid.NewGuid():N}@example.test");
        await Invitations(owner, (invitations, userId) => invitations.RemoveGuestParticipantAsync(declineEvt.PublicId, removed.PublicId, userId));
        await ConnectAsync(decliningGuest, removedToken, succeeds: false);
        var noGuests = await CreateEventAsync(owner, new EventModel
        {
            Name = "Invitees choose their path",
            Date = DateTimeOffset.UtcNow.AddDays(30),
            IsGiftExchange = true,
            EventUsers = []
        });
        Assert.True(noGuests.AllowGuestParticipants);
        var savedCelebration = await CreateEventAsync(owner, new EventModel
        {
            Name = "Birthday celebration",
            Date = DateTimeOffset.UtcNow.AddDays(30),
            IsGiftExchange = false,
            AllowGuestParticipants = true,
            EventUsers = []
        });
        Assert.False(savedCelebration.AllowGuestParticipants);
        savedCelebration.IsGiftExchange = true;
        savedCelebration.AllowGuestParticipants = null;
        Assert.True((await UpdateAsync(owner, savedCelebration)).AllowGuestParticipants);
    }

    private ApplicationDbContext OpenContext() =>
        factory.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccountAttachment_WaitsForTheEventLockAndRacingDrawKeepsTheMatchAccessible(bool automatic)
    {
        using var owner = factory.CreateBrowser();
        using var guest = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var evt = await CreateEventAsync(owner);
        using var scope = factory.Services.CreateScope();
        var invitations = scope.ServiceProvider.GetRequiredService<IEventInvitationService>();
        var exchange = scope.ServiceProvider.GetRequiredService<IGiftExchangeService>();
        var email = $"racing-claim-{Guid.NewGuid():N}@example.test";
        var invitation = await invitations.InviteByEmailToEventByPublicIdAsync(evt.PublicId, evt.CreatedBy!.Id, email);
        await ConnectAsync(guest, TokenFor(email));
        await PostFormAsync(guest, "guest/respond", new("displayName", "Cabin friend"), new("response", "accept"));
        var userId = "racing-" + invitation.PublicId;
        await using var blocker = OpenContext();
        blocker.Users.Add(new ApplicationUser
        {
            Id = userId,
            UserName = email,
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            EmailConfirmed = true
        });
        await blocker.SaveChangesAsync();
        var eventId = await blocker.Events.Where(e => e.PublicId == evt.PublicId).Select(e => e.Id).SingleAsync();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Events\" WHERE \"Id\" = {eventId} FOR UPDATE");
        Task attachment = automatic
            ? invitations.GetPendingInvitationsForUserAsync(userId)
            : invitations.ClaimEventInvitationByEmailAsync(evt.PublicId, userId, email);
        var draw = exchange.DrawNamesByPublicIdAsync(evt.PublicId, evt.CreatedBy.Id);
        await Task.Delay(200);
        var waitedForLock = !attachment.IsCompleted;
        await transaction.CommitAsync();
        await Task.WhenAll(attachment, draw);
        Assert.True(waitedForLock, "Account attachment must wait for the same event lock as drawing.");
        var match = await exchange.GetMyGiftExchangeByPublicIdAsync(evt.PublicId, userId);
        Assert.NotNull(match);
        await using var context = OpenContext();
        var participant = await context.EventUsers.SingleAsync(p => p.PublicId == invitation.PublicId);
        Assert.Equal(userId, participant.UserId);
        Assert.Equal("Cabin friend", participant.GuestDisplayName);
        Assert.Null(participant.GuestTokenHash);
    }

    [Fact]
    public async Task FailedDrawMail_DoesNotSkipLaterGuestsAndCancellationReturnsTheResetRequirement()
    {
        using var owner = factory.CreateBrowser();
        using var firstGuest = factory.CreateBrowser();
        using var secondGuest = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var evt = await CreateEventAsync(owner);
        using var scope = factory.Services.CreateScope();
        var invitations = scope.ServiceProvider.GetRequiredService<IEventInvitationService>();
        var firstEmail = $"first-draw-{Guid.NewGuid():N}@example.test";
        var secondEmail = $"second-draw-{Guid.NewGuid():N}@example.test";
        var first = await invitations.InviteByEmailToEventByPublicIdAsync(evt.PublicId, evt.CreatedBy!.Id, firstEmail);
        var second = await invitations.InviteByEmailToEventByPublicIdAsync(evt.PublicId, evt.CreatedBy.Id, secondEmail);
        await ConnectAsync(firstGuest, TokenFor(firstEmail));
        await ConnectAsync(secondGuest, TokenFor(secondEmail));
        await PostFormAsync(firstGuest, "guest/respond", new("displayName", "First guest"), new("response", "accept"));
        await PostFormAsync(secondGuest, "guest/respond", new("displayName", "Second guest"), new("response", "accept"));
        factory.Emails.FailGuestAddress = firstEmail;
        try
        {
            var result = await Assert.ThrowsAsync<HttpRequestException>(() => DrawAsync(owner, evt));
            Assert.Contains("Names were drawn", result.Message, StringComparison.Ordinal);
        }
        finally
        {
            factory.Emails.FailGuestAddress = null;
        }
        Assert.Contains(factory.Emails.Messages, m => m.To == secondEmail && m.Subject.StartsWith("Your private match is ready", StringComparison.Ordinal));
        await using var context = OpenContext();
        var firstParticipant = await context.EventUsers.SingleAsync(p => p.PublicId == first.PublicId);
        var secondParticipant = await context.EventUsers.SingleAsync(p => p.PublicId == second.PublicId);
        Assert.Null(firstParticipant.GuestEmailSentOn);
        Assert.NotNull(secondParticipant.GuestEmailSentOn);
        Assert.NotNull((await context.Events.SingleAsync(e => e.PublicId == evt.PublicId)).NamesDrawnOn);
        var cancellation = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Invitations(owner, (invitations, userId) => invitations.CancelEventInvitationByPublicIdAsync(firstParticipant.PublicId, userId)));
        Assert.Contains("Reset the gift exchange", cancellation.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GuestMatch_ShowsTheRegisteredRecipientsHandleWithoutTheirEmail()
    {
        using var owner = factory.CreateBrowser();
        using var guest = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var evt = await CreateEventAsync(owner);
        using var scope = factory.Services.CreateScope();
        var invitations = scope.ServiceProvider.GetRequiredService<IEventInvitationService>();
        var exchange = scope.ServiceProvider.GetRequiredService<IGiftExchangeService>();
        var email = $"recipient-name-{Guid.NewGuid():N}@example.test";
        await invitations.InviteByEmailToEventByPublicIdAsync(evt.PublicId, evt.CreatedBy!.Id, email);
        await ConnectAsync(guest, TokenFor(email));
        await PostFormAsync(guest, "guest/respond", new("displayName", "Morgan"), new("response", "accept"));
        await exchange.DrawNamesByPublicIdAsync(evt.PublicId, evt.CreatedBy.Id);
        await ConnectAsync(guest, TokenFor(email));
        await using var context = OpenContext();
        var recipient = await context.Users.SingleAsync(u => u.Id == evt.CreatedBy.Id);
        var originalName = recipient.UserName;
        try
        {
            recipient.UserName = "avery.person@example.test";
            await context.SaveChangesAsync();
            var assignmentId = await context.GiftExchanges.Where(g => g.Event!.PublicId == evt.PublicId && g.GiverId == null)
                .Select(g => g.PublicId).SingleAsync();
            await PostFormAsync(guest, "guest/open", new KeyValuePair<string, string>("assignmentPublicId", assignmentId));
            var page = await guest.GetPageAsync("guest");
            Assert.Contains("avery person", page);
            Assert.DoesNotContain("avery.person@example.test", page);
        }
        finally
        {
            recipient.UserName = originalName;
            await context.SaveChangesAsync();
        }
    }

    private static Task<TResult> Events<TResult>(OpenWishBrowser browser, Func<IEventService, string, Task<TResult>> action) =>
        browser.UseAsync(action);

    private static Task<TResult> Invitations<TResult>(OpenWishBrowser browser, Func<IEventInvitationService, string, Task<TResult>> action) =>
        browser.UseAsync(action);

    private static Task<TResult> Exchange<TResult>(OpenWishBrowser browser, Func<IGiftExchangeService, string, Task<TResult>> action) =>
        browser.UseAsync(action);

    private static Task DrawAsync(OpenWishBrowser owner, EventModel evt) =>
        Exchange(owner, (exchange, userId) => exchange.DrawNamesByPublicIdAsync(evt.PublicId, userId));

    private static Task<EventModel> UpdateAsync(OpenWishBrowser owner, EventModel evt) =>
        Events(owner, (events, userId) => events.UpdateEventByPublicIdAsync(evt.PublicId, evt, userId));

    private static Task<EventModel> CreateEventAsync(OpenWishBrowser owner, EventModel evt) =>
        Events(owner, (events, userId) => events.CreateEventAsync(evt, userId));

    private static Task<EventModel> CreateEventAsync(OpenWishBrowser owner) =>
        CreateEventAsync(owner, new EventModel
        {
            Name = $"Private guest event {Guid.NewGuid():N}",
            Date = DateTimeOffset.UtcNow.AddDays(30),
            Budget = 25,
            Description = "A thoughtful gift",
            IsGiftExchange = true,
            AllowGuestParticipants = true,
            UseGiftBoxReveal = true,
            EventUsers = []
        });

    private async Task<(EventUserModel Invitation, string Token)> InviteAsync(OpenWishBrowser owner, EventModel evt, string email)
    {
        var invitation = await Invitations(owner, (invitations, userId) => invitations.InviteByEmailToEventByPublicIdAsync(evt.PublicId, userId, email));
        var json = JsonSerializer.Serialize(invitation, OpenWishBrowser.Json);
        var token = TokenFor(email);
        Assert.DoesNotContain(token, json);
        Assert.DoesNotContain("guestTokenHash", json);
        return (invitation, token);
    }

    private string TokenFor(string email)
    {
        var message = factory.Emails.Messages.Last(m => m.To == email && m.Body.Contains("#access=", StringComparison.Ordinal));
        Assert.DoesNotContain("Your Gift Recipient", message.Body);
        return AccessTokenPattern().Match(message.Body).Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> ConnectAsync(OpenWishBrowser guest, string token, bool succeeds = true)
    {
        var response = await PostFormAsync(guest, "guest/access", new KeyValuePair<string, string>("token", token));
        Assert.Equal(succeeds ? "/guest" : "/guest?error=unavailable", response.Headers.Location!.OriginalString);
        return response;
    }

    private static async Task<HttpResponseMessage> PostFormAsync(OpenWishBrowser guest, string route,
        params KeyValuePair<string, string>[] fields)
    {
        var page = await guest.GetPageAsync("guest");
        var data = fields.Append(new KeyValuePair<string, string>("__RequestVerificationToken", OpenWishBrowser.AntiforgeryToken(page)));
        var response = await guest.Client.PostAsync(route, new FormUrlEncodedContent(data));
        Assert.True(response.StatusCode == HttpStatusCode.Redirect,
            $"Guest form {route} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response;
    }

    [GeneratedRegex("#access=([A-F0-9]{64})")]
    private static partial Regex AccessTokenPattern();
}

[CollectionDefinition(Name)]
public sealed class GuestEventIntegrationCollection : ICollectionFixture<OpenWishAppFactory>
{
    public const string Name = "OpenWish guest integration host";
}