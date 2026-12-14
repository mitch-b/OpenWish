using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWish.Application.Services;
using OpenWish.Data;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Tests.Services;

// Builds every wishlist slice over one database so tests can exercise a journey across them.
internal sealed class WishlistTestServices(
    IDbContextFactory<ApplicationDbContext> factory,
    IActivityService activityService,
    CurrencySettings? currencies = null)
{
    public WishlistService Wishlists { get; } = new(factory, activityService, NullLogger<WishlistService>.Instance);

    public WishlistItemService Items { get; } =
        new(factory, activityService, NullLogger<WishlistItemService>.Instance, currencies);

    public WishlistSharingService Sharing { get; } =
        new(factory, activityService, NullLogger<WishlistSharingService>.Instance);

    public WishlistItemCommentService Comments { get; } = new(factory, activityService);

    public WishlistItemReservationService Reservations { get; } = new(factory, activityService);
}