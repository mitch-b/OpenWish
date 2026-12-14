using Microsoft.EntityFrameworkCore;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Web.Services;

/// <summary>
/// Development-only fixtures for the browser verification. Each scenario creates the specific data one
/// journey needs and cannot practically set up through the UI; it is not a general-purpose API.
/// </summary>
public sealed class DevelopmentScenarioSeeder(
    DevelopmentDataSeeder personas,
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IEventService eventService,
    IEventInvitationService invitationService,
    IGiftExchangeService giftExchangeService)
{
    private const string FamilyWishlistPublicId = "demo-family-gift-ideas";
    private const string ConcurrentDeleteItemPublicId = "e2e-concurrent-delete-item";
    private const string ReleaseCheckItemPublicId = "e2e-release-check-mug";

    public static readonly IReadOnlyCollection<string> Scenarios =
    [
        "event",
        "gift-exchange",
        "gift-exchange-draw",
        "event-invitation",
        "event-participant",
        "event-wishlist",
        "event-wishlist-attach",
        "event-wishlist-detach",
        "owner-wishlist",
        "owner-concurrent-delete",
        "gift-plan-release-item",
        "occasions-kitchen"
    ];

    public Task<object> RunAsync(string scenario, string callerId, DevelopmentScenarioRequest request) => scenario switch
    {
        "event" => EventAsync(callerId, request, request.IsGiftExchange ?? false),
        "gift-exchange" => EventAsync(callerId, request, isGiftExchange: true),
        "gift-exchange-draw" => DrawAsync(callerId, request),
        "event-invitation" => InviteAsync(callerId, request),
        "event-participant" => AddParticipantAsync(callerId, request),
        "event-wishlist" => EventWishlistAsync(callerId, request),
        "event-wishlist-attach" => AttachAsync(callerId, request),
        "event-wishlist-detach" => DetachAsync(callerId, request),
        "owner-wishlist" => OwnerWishlistAsync(callerId, request),
        "owner-concurrent-delete" => ConcurrentDeleteAsync(callerId, request),
        "gift-plan-release-item" => ReleaseItemAsync(callerId, request),
        "occasions-kitchen" => KitchenAsync(callerId, request),
        _ => throw new KeyNotFoundException($"Unknown development scenario '{scenario}'.")
    };

    // Creates an event (optionally a gift exchange) with email invitations, accepted personas and a draw.
    private async Task<object> EventAsync(string callerId, DevelopmentScenarioRequest request, bool isGiftExchange)
    {
        if (request.DeletePublicId is { } deletePublicId)
        {
            await eventService.DeleteEventByPublicIdAsync(deletePublicId, callerId);
            return new { deleted = deletePublicId };
        }

        var created = await eventService.CreateEventAsync(new EventModel
        {
            Name = Required(request.Name, "name"),
            Description = request.Description,
            Date = request.Date ?? DateTimeOffset.UtcNow.AddDays(14),
            Budget = request.Budget,
            IsGiftExchange = isGiftExchange,
            GiftExchangeStyle = request.GiftExchangeStyle,
            UseGiftBoxReveal = request.UseGiftBoxReveal,
            AllowGuestParticipants = request.AllowGuestParticipants,
            Tags = [],
            EventUsers = []
        }, callerId);

        var invitations = new List<object>();
        foreach (var email in request.InviteEmails ?? [])
        {
            var invitation = await invitationService.InviteByEmailToEventByPublicIdAsync(created.PublicId, callerId, email);
            invitations.Add(new { email = email.Trim(), publicId = invitation.PublicId });
        }

        foreach (var persona in request.Participants ?? [])
        {
            var user = await RequirePersonaAsync(persona);
            await eventService.AddUserToEventByPublicIdAsync(created.PublicId, user.Id, callerId);
        }

        if (request.DrawNames == true)
        {
            await giftExchangeService.DrawNamesByPublicIdAsync(created.PublicId, callerId);
        }

        return new { publicId = created.PublicId, invitations };
    }

    private async Task<object> DrawAsync(string callerId, DevelopmentScenarioRequest request)
    {
        var eventPublicId = Required(request.EventPublicId, "eventPublicId");
        if (request.Reset == true)
        {
            await giftExchangeService.ResetGiftExchangeByPublicIdAsync(eventPublicId, callerId);
        }

        await giftExchangeService.DrawNamesByPublicIdAsync(eventPublicId, callerId);
        return new { publicId = eventPublicId };
    }

    private async Task<object> InviteAsync(string callerId, DevelopmentScenarioRequest request)
    {
        var invitation = await invitationService.InviteByEmailToEventByPublicIdAsync(
            Required(request.EventPublicId, "eventPublicId"), callerId, Required(request.Email, "email"));
        return new { publicId = invitation.PublicId };
    }

    private async Task<object> AddParticipantAsync(string callerId, DevelopmentScenarioRequest request)
    {
        var user = await RequirePersonaAsync(request.Persona);
        var eventPublicId = Required(request.EventPublicId, "eventPublicId");
        await eventService.AddUserToEventByPublicIdAsync(eventPublicId, user.Id, callerId);
        return new { publicId = eventPublicId, userName = user.UserName };
    }

    private async Task<object> EventWishlistAsync(string callerId, DevelopmentScenarioRequest request)
    {
        var wishlist = await eventService.CreateEventWishlistByPublicIdAsync(
            Required(request.EventPublicId, "eventPublicId"),
            new WishlistModel { Name = Required(request.Name, "name"), IsFriendsOnly = request.IsFriendsOnly ?? false },
            callerId);

        await using var context = await contextFactory.CreateDbContextAsync();
        var entity = await context.Wishlists.SingleAsync(list => list.PublicId == wishlist.PublicId);
        await AddItemsAsync(context, entity, request.Items);
        return new { publicId = wishlist.PublicId, name = wishlist.Name };
    }

    private async Task<object> AttachAsync(string callerId, DevelopmentScenarioRequest request)
    {
        var wishlist = await eventService.AttachWishlistByPublicIdAsync(
            Required(request.EventPublicId, "eventPublicId"), Required(request.WishlistPublicId, "wishlistPublicId"), callerId);
        return new { publicId = wishlist.PublicId };
    }

    private async Task<object> DetachAsync(string callerId, DevelopmentScenarioRequest request)
    {
        var detached = await eventService.DetachWishlistByPublicIdAsync(
            Required(request.EventPublicId, "eventPublicId"), Required(request.WishlistPublicId, "wishlistPublicId"), callerId);
        if (!detached)
        {
            throw new InvalidOperationException("The wishlist was not attached to the event.");
        }

        return new { publicId = request.WishlistPublicId };
    }

    // Creates a wishlist owned by the caller, or adds ideas to one the caller already owns.
    private async Task<object> OwnerWishlistAsync(string callerId, DevelopmentScenarioRequest request)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        Wishlist wishlist;
        if (request.WishlistPublicId is { } wishlistPublicId)
        {
            wishlist = await FindOwnedWishlistAsync(context, wishlistPublicId, callerId);
        }
        else
        {
            wishlist = new Wishlist
            {
                Name = Required(request.Name, "name"),
                Icon = request.Icon,
                OwnerId = callerId,
                IsPrivate = request.IsPrivate ?? false,
                IsFriendsOnly = request.IsFriendsOnly ?? false
            };
            context.Wishlists.Add(wishlist);
            await context.SaveChangesAsync();
        }

        await AddItemsAsync(context, wishlist, request.Items);
        return new { publicId = wishlist.PublicId, name = wishlist.Name };
    }

    // An owner idea with a comment and a friend's reservation, deleted concurrently by two tabs.
    private async Task<object> ConcurrentDeleteAsync(string callerId, DevelopmentScenarioRequest request)
    {
        var friend = await RequirePersonaAsync("friend");
        await using var context = await contextFactory.CreateDbContextAsync();
        var wishlist = await FindOwnedWishlistAsync(context, Required(request.WishlistPublicId, "wishlistPublicId"), callerId);
        var item = await AddItemAsync(context, wishlist, new DevelopmentScenarioItem
        {
            PublicId = ConcurrentDeleteItemPublicId,
            Name = "Concurrent delete verification item",
            Description = "Synthetic item for PostgreSQL deletion verification"
        });
        context.ItemComments.Add(new ItemComment { Text = "Synthetic dependent comment", WishlistItemId = item.Id, UserId = callerId });
        context.ItemReservations.Add(new ItemReservation
        {
            WishlistItemId = item.Id,
            UserId = friend.Id,
            ReservationDate = DateTimeOffset.UtcNow
        });
        await context.SaveChangesAsync();
        return new { publicId = item.PublicId };
    }

    // An idea on the owner's family list that the calling shopper has reserved, for the gift plan release check.
    private async Task<object> ReleaseItemAsync(string callerId, DevelopmentScenarioRequest request)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        if (string.Equals(request.Action, "delete", StringComparison.OrdinalIgnoreCase))
        {
            var existing = await context.WishlistItems
                .SingleOrDefaultAsync(item => item.PublicId == ReleaseCheckItemPublicId && !item.Deleted);
            if (existing is not null)
            {
                existing.Deleted = true;
                existing.UpdatedOn = DateTimeOffset.UtcNow;
                await context.SaveChangesAsync();
            }

            return new { publicId = ReleaseCheckItemPublicId };
        }

        var wishlist = await context.Wishlists.SingleAsync(list => list.PublicId == FamilyWishlistPublicId && !list.Deleted);
        var mug = await AddItemAsync(context, wishlist, new DevelopmentScenarioItem
        {
            PublicId = ReleaseCheckItemPublicId,
            Name = "Release check mug",
            Price = 12
        });
        context.ItemReservations.Add(new ItemReservation
        {
            WishlistItemId = mug.Id,
            UserId = callerId,
            ReservationDate = DateTimeOffset.UtcNow
        });
        await context.SaveChangesAsync();
        return new { publicId = mug.PublicId };
    }

    // The owner's kitchen list on the finished cookout: a duplicate pair and an idea to mark received.
    private async Task<object> KitchenAsync(string callerId, DevelopmentScenarioRequest request)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var wishlist = new Wishlist { Name = "Kitchen Wishes", Icon = "🍳", OwnerId = callerId };
        context.Wishlists.Add(wishlist);
        await context.SaveChangesAsync();
        await AddItemsAsync(context, wishlist,
        [
            new() { PublicId = "occasions-skillet-given", Name = "Cast-Iron Skillet", Url = "https://example.com/skillet", Price = 38 },
            new() { PublicId = "occasions-skillet-again", Name = "Cast-Iron Skillet, 12 inch", Url = "https://www.example.com/skillet/", Price = 42 },
            new() { PublicId = "occasions-linen-apron", Name = "Linen Apron", Price = 26 }
        ]);

        await eventService.AttachWishlistByPublicIdAsync(
            Required(request.EventPublicId, "eventPublicId"), wishlist.PublicId, callerId);
        return new { publicId = wishlist.PublicId };
    }

    private static async Task<Wishlist> FindOwnedWishlistAsync(ApplicationDbContext context, string publicId, string ownerId) =>
        await context.Wishlists.SingleOrDefaultAsync(list => list.PublicId == publicId && list.OwnerId == ownerId && !list.Deleted)
        ?? throw new KeyNotFoundException($"Wishlist {publicId} is not one of the caller's lists.");

    private static async Task AddItemsAsync(ApplicationDbContext context, Wishlist wishlist, IEnumerable<DevelopmentScenarioItem>? items)
    {
        foreach (var item in items ?? [])
        {
            await AddItemAsync(context, wishlist, item);
        }
    }

    private static async Task<WishlistItem> AddItemAsync(ApplicationDbContext context, Wishlist wishlist, DevelopmentScenarioItem item)
    {
        if (item.PublicId is { } publicId &&
            await context.WishlistItems.SingleOrDefaultAsync(existing => existing.PublicId == publicId) is { } existing)
        {
            if (existing.Deleted)
            {
                throw new InvalidOperationException($"Fixture idea {publicId} was already used and deleted.");
            }

            return existing;
        }

        var nextOrder = (await context.WishlistItems
            .Where(existing => existing.WishlistId == wishlist.Id && !existing.Deleted)
            .MaxAsync(existing => existing.OrderIndex) ?? -1) + 1;
        var entity = new WishlistItem
        {
            Name = Required(item.Name, "item name"),
            Description = item.Description,
            Url = item.Url,
            Price = item.Price,
            WhereToBuy = item.WhereToBuy,
            Priority = item.Priority,
            IsPrivate = item.IsPrivate,
            WishlistId = wishlist.Id,
            OrderIndex = nextOrder
        };
        if (item.PublicId is not null)
        {
            entity.PublicId = item.PublicId;
        }

        context.WishlistItems.Add(entity);
        await context.SaveChangesAsync();
        return entity;
    }

    private async Task<ApplicationUser> RequirePersonaAsync(string? persona) =>
        await personas.EnsureUserAsync(persona)
        ?? throw new InvalidOperationException($"Unknown development persona '{persona}'.");

    private static string Required(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException($"The {name} is required.") : value;
}

public sealed class DevelopmentScenarioRequest
{
    public string? Action { get; set; }
    public bool? AllowGuestParticipants { get; set; }
    public decimal? Budget { get; set; }
    public DateTimeOffset? Date { get; set; }
    public string? DeletePublicId { get; set; }
    public string? Description { get; set; }
    public bool? DrawNames { get; set; }
    public string? Email { get; set; }
    public string? EventPublicId { get; set; }
    public string? GiftExchangeStyle { get; set; }
    public string? Icon { get; set; }
    public string[]? InviteEmails { get; set; }
    public bool? IsFriendsOnly { get; set; }
    public bool? IsGiftExchange { get; set; }
    public bool? IsPrivate { get; set; }
    public List<DevelopmentScenarioItem>? Items { get; set; }
    public string? Name { get; set; }
    public string[]? Participants { get; set; }
    public string? Persona { get; set; }
    public bool? Reset { get; set; }
    public bool? UseGiftBoxReveal { get; set; }
    public string? WishlistPublicId { get; set; }
}

public sealed class DevelopmentScenarioItem
{
    public string? Description { get; set; }
    public bool IsPrivate { get; set; }
    public string? Name { get; set; }
    public decimal? Price { get; set; }
    public int? Priority { get; set; }
    public string? PublicId { get; set; }
    public string? Url { get; set; }
    public string? WhereToBuy { get; set; }
}