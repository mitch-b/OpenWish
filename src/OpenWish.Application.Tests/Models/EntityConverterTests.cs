using OpenWish.Application.Converters;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using Xunit;

namespace OpenWish.Application.Tests.Models;

public class EntityConverterTests
{
    [Fact]
    public void ApplyWishlistUpdate_PreservesServerOwnedFields()
    {
        var entity = new Wishlist
        {
            PublicId = "server-public-id",
            Name = "Original name",
            OwnerId = "owner-id",
            Deleted = false
        };
        var model = new WishlistModel
        {
            Name = "Updated name",
            PublicId = "attacker-public-id",
            OwnerId = "attacker-id",
            Deleted = true
        };

        model.ApplyTo(entity, model.Name);

        Assert.Equal("server-public-id", entity.PublicId);
        Assert.Equal("owner-id", entity.OwnerId);
        Assert.False(entity.Deleted);
        Assert.Equal("Updated name", entity.Name);
    }

    [Fact]
    public void ApplyWishlistItemUpdate_PreservesConnectedAppProvenance()
    {
        var entity = new WishlistItem
        {
            Name = "Wool coat",
            SourceConnectionId = 7,
            SourceAppName = "Studio Notebook",
            ExternalId = "coat-1"
        };
        var model = new WishlistItemModel { Name = "Wool coat, charcoal", SourceAppName = "Spoofed app" };

        model.ApplyTo(entity);

        Assert.Equal("Wool coat, charcoal", entity.Name);
        Assert.Equal(7, entity.SourceConnectionId);
        Assert.Equal("Studio Notebook", entity.SourceAppName);
        Assert.Equal("coat-1", entity.ExternalId);
        Assert.Equal("Studio Notebook", entity.ToModel().SourceAppName);
    }

    [Fact]
    public void ApplyEventUpdate_PreservesServerOwnedFields()
    {
        var entity = new Event
        {
            Name = "Original event",
            CreatedBy = new ApplicationUser(),
            PublicId = "server-public-id",
            Deleted = false
        };
        var model = new EventModel
        {
            Name = "Updated event",
            PublicId = "attacker-public-id",
            Deleted = true
        };

        model.ApplyTo(entity);

        Assert.Equal("server-public-id", entity.PublicId);
        Assert.False(entity.Deleted);
        Assert.Equal("Updated event", entity.Name);
    }

    [Fact]
    public void ConvertEvent_PreservesUtcDateAndTagOrder()
    {
        var date = new DateTimeOffset(2026, 12, 24, 19, 30, 0, TimeSpan.FromHours(2));
        var request = new EventModel
        {
            Name = "Holiday exchange",
            Date = date,
            Tags = ["family", "", "holiday", "family"]
        };

        var entity = request.ToEntity(new ApplicationUser());

        Assert.Equal(date, entity.Date);
        Assert.Equal(TimeSpan.Zero, entity.Date.Offset);
        Assert.Equal("family,,holiday,family", entity.Tags);
        Assert.Equal(new[] { "family", "holiday", "family" }, entity.ToModel().Tags);
    }

    [Fact]
    public void CreatePairingRule_UsesServerOwnedPublicIdAndActiveState()
    {
        var request = new CustomPairingRuleModel
        {
            PublicId = "client-public-id",
            Deleted = true,
            RuleType = "Exclusion",
            RuleDescription = "Do not pair these participants"
        };

        var rule = request.ToEntity(eventId: 7);

        Assert.True(Guid.TryParse(rule.PublicId, out _));
        Assert.NotEqual(request.PublicId, rule.PublicId);
        Assert.False(rule.Deleted);
    }

    [Fact]
    public void ConvertWishlistPermission_UsesSameModelForLoadedBackReference()
    {
        var wishlist = new Wishlist { Name = "Gift ideas", OwnerId = "owner" };
        var permission = new WishlistPermission
        {
            Wishlist = wishlist,
            UserId = "friend",
            PermissionType = "View"
        };
        wishlist.Permissions = [permission];

        var model = permission.ToModel();

        var parent = Assert.IsType<WishlistModel>(model.Wishlist);
        Assert.Same(model, Assert.Single(parent.Permissions));
    }
}