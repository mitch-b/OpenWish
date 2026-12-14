using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using OpenWish.Data.Entities;
using OpenWish.Data.Extensions;

namespace OpenWish.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    // Money columns store four decimal places for any currency; drop the padding zeros on read
    // so a stored 75.0000 surfaces as 75 rather than leaking the column scale into forms and APIs.
    private static readonly ValueConverter<decimal, decimal> _amountScale = new(
        amount => amount,
        amount => amount / 1.0000000000000000000000000000m);

    public DbSet<Event> Events { get; set; }
    public DbSet<EventUser> EventUsers { get; set; }
    public DbSet<Wishlist> Wishlists { get; set; }
    public DbSet<WishlistItem> WishlistItems { get; set; }
    public DbSet<WillPurchase> WillPurchases { get; set; }
    public DbSet<Notification> Notifications { get; set; }
    public DbSet<GiftExchange> GiftExchanges { get; set; }
    public DbSet<CustomPairingRule> CustomPairingRules { get; set; }
    public DbSet<PublicWishlist> PublicWishlists { get; set; }
    public DbSet<WishlistComment> WishlistComments { get; set; }
    public DbSet<WishlistReaction> WishlistReactions { get; set; }
    public DbSet<Comment> Comments { get; set; }
    public DbSet<ItemReaction> ItemReactions { get; set; }

    // Social features
    public DbSet<Friend> Friends { get; set; }
    public DbSet<FriendRequest> FriendRequests { get; set; }
    public DbSet<PendingFriendInvite> PendingFriendInvites { get; set; }
    public DbSet<FriendJoinCode> FriendJoinCodes { get; set; }
    public DbSet<WishlistPermission> WishlistPermissions { get; set; }
    public DbSet<Circle> Circles { get; set; }
    public DbSet<CircleMember> CircleMembers { get; set; }
    public DbSet<CircleWishlist> CircleWishlists { get; set; }
    public DbSet<ItemComment> ItemComments { get; set; }
    public DbSet<ItemReservation> ItemReservations { get; set; }
    public DbSet<ActivityLog> ActivityLogs { get; set; }

    // Connected apps
    public DbSet<IntegrationConnection> IntegrationConnections { get; set; }
    public DbSet<IntegrationConnectionWishlist> IntegrationConnectionWishlists { get; set; }
    public DbSet<IntegrationAuthorizationCode> IntegrationAuthorizationCodes { get; set; }
    public DbSet<IntegrationClientRegistration> IntegrationClientRegistrations { get; set; }

    // Operator console
    public DbSet<InstanceSettings> InstanceSettings { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Add indexes for PublicId on entities that need public access
        modelBuilder.Entity<Wishlist>()
            .HasIndex(w => w.PublicId)
            .IsUnique();

        modelBuilder.Entity<Wishlist>().Property(w => w.PublicShareToken).HasMaxLength(64);
        modelBuilder.Entity<Wishlist>().HasIndex(w => w.PublicShareToken).IsUnique();

        modelBuilder.Entity<Event>()
            .HasIndex(e => e.PublicId)
            .IsUnique();

        modelBuilder.Entity<Event>()
            .HasOne(e => e.CopiedFromEvent)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<Event>()
            .HasOne(e => e.AvoidPairingsFromEvent)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<Event>()
            .Property(e => e.Budget)
            .HasColumnType("decimal(13,4)")
            .HasConversion(_amountScale);

        modelBuilder.Entity<Event>()
            .Property(e => e.GiftExchangeStyle)
            .HasMaxLength(32)
            .HasDefaultValue("GiftExchange");

        modelBuilder.Entity<CustomPairingRule>()
            .HasOne(cpr => cpr.SourceUser)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<CustomPairingRule>()
            .HasOne(cpr => cpr.TargetUser)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<EventUser>()
            .HasOne(eu => eu.User)
            .WithMany()
            .HasForeignKey(eu => eu.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<EventUser>().Property(eu => eu.GuestDisplayName).HasMaxLength(80);
        modelBuilder.Entity<EventUser>().Property(eu => eu.GuestTokenHash).HasMaxLength(64);
        modelBuilder.Entity<EventUser>().HasIndex(eu => eu.GuestTokenHash).IsUnique();
        modelBuilder.Entity<GiftExchange>()
            .HasOne(ge => ge.GiverParticipant).WithMany()
            .HasForeignKey(ge => ge.GiverParticipantId).OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<GiftExchange>()
            .HasOne(ge => ge.ReceiverParticipant).WithMany()
            .HasForeignKey(ge => ge.ReceiverParticipantId).OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<GiftExchange>()
            .HasOne(ge => ge.Receiver)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<GiftExchange>()
            .Property(e => e.Budget)
            .HasColumnType("decimal(13,4)")
            .HasConversion(_amountScale);

        modelBuilder.Entity<GiftExchange>()
            .HasOne(ge => ge.Giver)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<WishlistItem>()
            .Property(wli => wli.Price)
            .HasColumnType("decimal(13,4)")
            .HasConversion(_amountScale);

        modelBuilder.Entity<WishlistItem>().Property(item => item.PriceCurrency).HasMaxLength(3);
        modelBuilder.Entity<Event>().Property(evt => evt.BudgetCurrency).HasMaxLength(3);
        modelBuilder.Entity<GiftExchange>().Property(exchange => exchange.BudgetCurrency).HasMaxLength(3);

        modelBuilder.Entity<WishlistItem>()
            .Property(wli => wli.CreationRequestHash)
            .HasMaxLength(64);

        modelBuilder.Entity<WishlistItem>()
            .HasIndex(wli => new { wli.WishlistId, wli.PublicId })
            .IsUnique();

        modelBuilder.Entity<WishlistItem>()
            .Property(wli => wli.SourceAppName)
            .HasMaxLength(80);

        modelBuilder.Entity<WishlistItem>()
            .Property(wli => wli.ExternalId)
            .HasMaxLength(200);

        modelBuilder.Entity<WishlistItem>()
            .HasOne(wli => wli.SourceConnection)
            .WithMany()
            .HasForeignKey(wli => wli.SourceConnectionId)
            .OnDelete(DeleteBehavior.SetNull);

        // An app's external identifier names one active idea for that person.
        modelBuilder.Entity<WishlistItem>()
            .HasIndex(wli => new { wli.SourceConnectionId, wli.ExternalId })
            .IsUnique()
            .HasFilter("\"Deleted\" = false AND \"SourceConnectionId\" IS NOT NULL AND \"ExternalId\" IS NOT NULL");

        // Connected apps
        modelBuilder.Entity<IntegrationConnection>()
            .HasIndex(c => c.PublicId)
            .IsUnique();

        modelBuilder.Entity<IntegrationConnection>()
            .HasIndex(c => new { c.UserId, c.ClientId })
            .IsUnique();

        modelBuilder.Entity<IntegrationConnection>()
            .HasIndex(c => c.AccessTokenHash)
            .IsUnique()
            .HasFilter("\"AccessTokenHash\" IS NOT NULL");

        modelBuilder.Entity<IntegrationConnection>()
            .Property(c => c.ClientId)
            .HasMaxLength(100);

        modelBuilder.Entity<IntegrationConnection>()
            .Property(c => c.AppName)
            .HasMaxLength(80);

        modelBuilder.Entity<IntegrationConnection>()
            .Property(c => c.AccessTokenHash)
            .HasMaxLength(64);

        modelBuilder.Entity<IntegrationConnection>()
            .HasIndex(c => c.RefreshTokenHash)
            .IsUnique()
            .HasFilter("\"RefreshTokenHash\" IS NOT NULL");

        modelBuilder.Entity<IntegrationConnection>()
            .HasIndex(c => c.PreviousRefreshTokenHash)
            .HasFilter("\"PreviousRefreshTokenHash\" IS NOT NULL");

        modelBuilder.Entity<IntegrationConnection>()
            .Property(c => c.RefreshTokenHash)
            .HasMaxLength(64);

        modelBuilder.Entity<IntegrationConnection>()
            .Property(c => c.PreviousRefreshTokenHash)
            .HasMaxLength(64);

        modelBuilder.Entity<IntegrationClientRegistration>()
            .HasIndex(r => r.ClientId)
            .IsUnique();

        modelBuilder.Entity<IntegrationClientRegistration>()
            .Property(r => r.ClientId)
            .HasMaxLength(100);

        modelBuilder.Entity<IntegrationClientRegistration>()
            .Property(r => r.ClientName)
            .HasMaxLength(80);

        modelBuilder.Entity<IntegrationClientRegistration>()
            .Property(r => r.ClientUri)
            .HasMaxLength(2048);

        modelBuilder.Entity<IntegrationClientRegistration>()
            .Property(r => r.RedirectUris)
            .HasMaxLength(8192);

        modelBuilder.Entity<IntegrationClientRegistration>()
            .Property(r => r.SecretHash)
            .HasMaxLength(64);

        modelBuilder.Entity<IntegrationConnection>()
            .HasOne(c => c.User)
            .WithMany()
            .HasForeignKey(c => c.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<IntegrationConnection>()
            .HasOne(c => c.DefaultWishlist)
            .WithMany()
            .HasForeignKey(c => c.DefaultWishlistId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<IntegrationConnectionWishlist>()
            .HasKey(cw => new { cw.IntegrationConnectionId, cw.WishlistId });

        modelBuilder.Entity<IntegrationConnectionWishlist>()
            .HasOne(cw => cw.IntegrationConnection)
            .WithMany(c => c.AllowedWishlists)
            .HasForeignKey(cw => cw.IntegrationConnectionId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<IntegrationConnectionWishlist>()
            .HasOne(cw => cw.Wishlist)
            .WithMany()
            .HasForeignKey(cw => cw.WishlistId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<IntegrationAuthorizationCode>()
            .HasIndex(code => code.CodeHash)
            .IsUnique();

        modelBuilder.Entity<IntegrationAuthorizationCode>()
            .Property(code => code.CodeHash)
            .HasMaxLength(64);

        modelBuilder.Entity<IntegrationAuthorizationCode>()
            .Property(code => code.ClientId)
            .HasMaxLength(100);

        modelBuilder.Entity<IntegrationAuthorizationCode>()
            .Property(code => code.RedirectUri)
            .HasMaxLength(2048);

        modelBuilder.Entity<IntegrationAuthorizationCode>()
            .Property(code => code.CodeChallenge)
            .HasMaxLength(128);

        modelBuilder.Entity<IntegrationAuthorizationCode>()
            .Property(code => code.GrantedWishlistIds)
            .HasMaxLength(2048);

        modelBuilder.Entity<IntegrationAuthorizationCode>()
            .HasOne(code => code.User)
            .WithMany()
            .HasForeignKey(code => code.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<WishlistComment>()
            .HasOne(wc => wc.User)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<WishlistReaction>()
            .HasOne(wr => wr.User)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<Comment>()
            .HasOne(c => c.User)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<ItemReaction>()
            .HasOne(ir => ir.User)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<Notification>()
            .HasOne(n => n.User)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<PublicWishlist>()
            .HasOne(pw => pw.Owner)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<Wishlist>()
            .HasOne(w => w.Owner)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<WillPurchase>()
            .HasOne(wp => wp.Purchaser)
            .WithMany()
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<EventUser>()
            .HasKey(eu => eu.Id);

        modelBuilder.Entity<EventUser>()
            .HasOne(eu => eu.Event)
            .WithMany(e => e.EventUsers)
            .HasForeignKey(eu => eu.EventId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<EventUser>()
            .HasOne(eu => eu.User)
            .WithMany(u => u.EventUsers)
            .HasForeignKey(eu => eu.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        // Social features - Friend relationships
        modelBuilder.Entity<Friend>()
            .HasKey(f => new { f.UserId, f.FriendUserId });

        modelBuilder.Entity<Friend>()
            .HasOne(f => f.User)
            .WithMany(u => u.Friends)
            .HasForeignKey(f => f.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<Friend>()
            .HasOne(f => f.FriendUser)
            .WithMany()
            .HasForeignKey(f => f.FriendUserId)
            .OnDelete(DeleteBehavior.NoAction);

        // Friend requests
        modelBuilder.Entity<FriendRequest>()
            .HasOne(fr => fr.Requester)
            .WithMany(u => u.SentFriendRequests)
            .HasForeignKey(fr => fr.RequesterId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<FriendRequest>()
            .HasOne(fr => fr.Receiver)
            .WithMany(u => u.ReceivedFriendRequests)
            .HasForeignKey(fr => fr.ReceiverId)
            .OnDelete(DeleteBehavior.NoAction);

        // Pending friend invites (email-based invites to non-registered users)
        modelBuilder.Entity<PendingFriendInvite>()
            .HasOne(pfi => pfi.Sender)
            .WithMany()
            .HasForeignKey(pfi => pfi.SenderUserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<PendingFriendInvite>()
            .HasIndex(pfi => new { pfi.SenderUserId, pfi.Email })
            .IsUnique()
            .HasFilter("\"Deleted\" = false");

        modelBuilder.Entity<FriendJoinCode>()
            .HasOne(c => c.User)
            .WithMany()
            .HasForeignKey(c => c.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<FriendJoinCode>()
            .HasIndex(c => c.CodeHash)
            .IsUnique()
            .HasFilter("\"Deleted\" = false");

        // Wishlist permissions
        modelBuilder.Entity<WishlistPermission>()
            .HasOne(wp => wp.User)
            .WithMany(u => u.WishlistPermissions)
            .HasForeignKey(wp => wp.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<WishlistPermission>()
            .HasOne(wp => wp.Wishlist)
            .WithMany(w => w.Permissions)
            .HasForeignKey(wp => wp.WishlistId)
            .OnDelete(DeleteBehavior.NoAction);

        // Circles
        modelBuilder.Entity<Circle>()
            .HasIndex(c => c.PublicId)
            .IsUnique();

        modelBuilder.Entity<Circle>()
            .HasIndex(c => c.OwnerId);

        modelBuilder.Entity<Circle>()
            .HasOne(c => c.Owner)
            .WithMany()
            .HasForeignKey(c => c.OwnerId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<CircleMember>()
            .HasIndex(m => new { m.CircleId, m.UserId });

        modelBuilder.Entity<CircleMember>()
            .HasOne(m => m.Circle)
            .WithMany(c => c.Members)
            .HasForeignKey(m => m.CircleId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<CircleMember>()
            .HasOne(m => m.User)
            .WithMany()
            .HasForeignKey(m => m.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<CircleWishlist>()
            .HasIndex(w => new { w.CircleId, w.WishlistId });

        modelBuilder.Entity<CircleWishlist>()
            .HasOne(w => w.Circle)
            .WithMany(c => c.Wishlists)
            .HasForeignKey(w => w.CircleId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<CircleWishlist>()
            .HasOne(w => w.Wishlist)
            .WithMany()
            .HasForeignKey(w => w.WishlistId)
            .OnDelete(DeleteBehavior.NoAction);

        // Item comments
        modelBuilder.Entity<ItemComment>()
            .HasOne(ic => ic.User)
            .WithMany()
            .HasForeignKey(ic => ic.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<ItemComment>()
            .HasOne(ic => ic.WishlistItem)
            .WithMany()
            .HasForeignKey(ic => ic.WishlistItemId)
            .OnDelete(DeleteBehavior.NoAction);

        // Item reservations
        modelBuilder.Entity<ItemReservation>().Property(r => r.GuestBrowserHash).HasMaxLength(64);
        modelBuilder.Entity<ItemReservation>().Property(r => r.GuestDisplayName).HasMaxLength(80);
        modelBuilder.Entity<ItemReservation>().ToTable(table => table.HasCheckConstraint(
            "CK_ItemReservations_OneReserver",
            """("UserId" IS NULL) <> ("GuestBrowserHash" IS NULL)"""));

        modelBuilder.Entity<ItemReservation>()
            .HasOne(ir => ir.User)
            .WithMany()
            .HasForeignKey(ir => ir.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<ItemReservation>()
            .HasOne(ir => ir.WishlistItem)
            .WithMany()
            .HasForeignKey(ir => ir.WishlistItemId)
            .OnDelete(DeleteBehavior.NoAction);

        // Activity logs
        modelBuilder.Entity<ActivityLog>()
            .HasOne(al => al.User)
            .WithMany(u => u.Activities)
            .HasForeignKey(al => al.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<ActivityLog>()
            .HasOne(al => al.Wishlist)
            .WithMany()
            .HasForeignKey(al => al.WishlistId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<ActivityLog>()
            .HasOne(al => al.WishlistItem)
            .WithMany()
            .HasForeignKey(al => al.WishlistItemId)
            .OnDelete(DeleteBehavior.NoAction);

        SqlDefaultValueAttributeConvention.Apply(modelBuilder);
    }

    public async Task<int> SaveChangesAsync()
    {
        return await base.SaveChangesAsync();
    }
}