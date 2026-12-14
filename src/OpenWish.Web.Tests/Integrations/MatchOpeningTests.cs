using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed class MatchOpeningTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task Opening_PersistsOnceAndRejectsOtherPeoplesAssignmentsAndStaleDraws()
    {
        using var owner = factory.CreateBrowser();
        using var friend = factory.CreateBrowser();
        using var outsider = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        await friend.SignInAsync("friend");
        await outsider.SignInAsync("guest");
        var evt = await owner.UseAsync<IEventService, EventModel>((events, userId) => events.CreateEventAsync(new EventModel
        {
            Name = $"Unwrap {Guid.NewGuid():N}",
            Date = DateTimeOffset.UtcNow.AddDays(30),
            IsGiftExchange = true,
            UseGiftBoxReveal = true,
            EventUsers = []
        }, userId));
        var invitation = await owner.UseAsync<IEventInvitationService, EventUserModel>((invitations, userId) =>
            invitations.InviteByEmailToEventByPublicIdAsync(evt.PublicId, userId, "playwright-friend@openwish.local"));
        Assert.True(await friend.UseAsync<IEventInvitationService, bool>((invitations, userId) =>
            invitations.AcceptEventInvitationByPublicIdAsync(invitation.PublicId, userId)));
        await DrawAsync(owner, evt);
        var ownMatch = await MyMatchAsync(owner, evt);
        var friendMatch = await MyMatchAsync(friend, evt);
        Assert.Null(friendMatch.MatchOpenedOn);
        Task<GiftExchangeModel> open(OpenWishBrowser browser) => browser.UseAsync<IGiftExchangeService, GiftExchangeModel>((exchange, userId) =>
            exchange.OpenGiftExchangeMatchAsync(evt.PublicId, friendMatch.PublicId, userId));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => open(outsider));
        await Assert.ThrowsAsync<InvalidOperationException>(() => open(owner));
        var concurrent = await Task.WhenAll(open(friend), open(friend));
        var (first, repeated) = (concurrent[0], concurrent[1]);
        Assert.NotNull(first.MatchOpenedOn);
        Assert.Equal(first.MatchOpenedOn, repeated.MatchOpenedOn);
        Assert.Equal(friendMatch.ReceiverId, first.ReceiverId);
        Assert.Equal(first.MatchOpenedOn, (await MyMatchAsync(friend, evt)).MatchOpenedOn);
        Assert.Null((await MyMatchAsync(owner, evt)).MatchOpenedOn);

        await owner.UseAsync<IGiftExchangeService>((exchange, userId) => exchange.ResetGiftExchangeByPublicIdAsync(evt.PublicId, userId));
        await DrawAsync(owner, evt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => open(friend));
        var redrawn = await MyMatchAsync(friend, evt);
        Assert.NotEqual(friendMatch.PublicId, redrawn.PublicId);
        Assert.Null(redrawn.MatchOpenedOn);
        Assert.NotEqual(ownMatch.PublicId, redrawn.PublicId);
    }

    [Fact]
    public async Task RevealChoice_DefaultsOffAndSurvivesOmittedUpdatesAndRunAgain()
    {
        using var owner = factory.CreateBrowser();
        await owner.SignInAsync("owner");
        var evt = await owner.UseAsync<IEventService, EventModel>((events, userId) => events.CreateEventAsync(new EventModel
        {
            Name = $"Reveal choice {Guid.NewGuid():N}",
            Date = DateTimeOffset.UtcNow.AddDays(30),
            IsGiftExchange = true,
            EventUsers = []
        }, userId));
        Assert.False(evt.UseGiftBoxReveal);
        Task update() => owner.UseAsync<IEventService>((events, userId) => events.UpdateEventByPublicIdAsync(evt.PublicId, evt, userId));
        Task<EventModel> get() => owner.UseAsync<IEventService, EventModel>((events, userId) => events.GetEventByPublicIdAsync(evt.PublicId, userId));

        evt.UseGiftBoxReveal = true;
        await update();
        evt.UseGiftBoxReveal = null;
        await update();
        Assert.True((await get()).UseGiftBoxReveal);
        var copy = await owner.UseAsync<IEventService, EventModel>((events, userId) => events.RunEventAgainByPublicIdAsync(
            evt.PublicId, new RunEventAgainRequest { Name = "Another unwrap", Date = DateTimeOffset.UtcNow.AddDays(60) }, userId));
        Assert.True(copy.UseGiftBoxReveal);
        evt.UseGiftBoxReveal = false;
        await update();
        Assert.False((await get()).UseGiftBoxReveal);
    }

    private static Task DrawAsync(OpenWishBrowser owner, EventModel evt) =>
        owner.UseAsync<IGiftExchangeService>((exchange, userId) => exchange.DrawNamesByPublicIdAsync(evt.PublicId, userId));

    private static async Task<GiftExchangeModel> MyMatchAsync(OpenWishBrowser browser, EventModel evt) =>
        (await browser.UseAsync<IGiftExchangeService, GiftExchangeModel?>((exchange, userId) =>
            exchange.GetMyGiftExchangeByPublicIdAsync(evt.PublicId, userId)))!;
}