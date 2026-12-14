using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenWish.Application.Converters;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Services;

public class FriendService(IServiceScopeFactory scopeFactory,
    INotificationService notificationService,
    IAppEmailSender emailSender,
    IOptions<OpenWishSettings> openWishSettings,
    ILogger<FriendService> logger) : IFriendService
{
    private const int MaxFriendSuggestions = 20;
    private const int MaxInvitesPerBatch = 20;
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly INotificationService _notificationService = notificationService;
    private readonly IAppEmailSender _emailSender = emailSender;
    private readonly string? _baseUri = openWishSettings.Value.BaseUri;
    private readonly ILogger<FriendService> _logger = logger;

    public async Task<IEnumerable<ApplicationUserModel>> GetFriendsAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var friends = await context.Friends
            .AsNoTracking()
            .Include(f => f.FriendUser)
            .Where(f => f.UserId == userId && !f.Deleted)
            .Select(f => f.FriendUser)
            .ToListAsync();

        return friends.Select(friend => friend.ToModel()!).ToList();
    }

    public async Task<IEnumerable<FriendSuggestionModel>> GetFriendSuggestionsAsync(string userId, int maxResults = 5)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));
        if (maxResults < 1)
        {
            return [];
        }

        maxResults = Math.Min(maxResults, MaxFriendSuggestions);

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var excluded = new HashSet<string>(StringComparer.Ordinal) { userId };
        excluded.UnionWith(await context.Friends
            .Where(f => !f.Deleted && (f.UserId == userId || f.FriendUserId == userId))
            .Select(f => f.UserId == userId ? f.FriendUserId : f.UserId)
            .ToListAsync());
        excluded.UnionWith(await context.FriendRequests
            .Where(r => !r.Deleted && r.Status == "Pending" && (r.RequesterId == userId || r.ReceiverId == userId))
            .Select(r => r.RequesterId == userId ? r.ReceiverId : r.RequesterId)
            .ToListAsync());

        // Only people in the same live event or on the same wishlist, never a directory search.
        var myEventIds = await context.EventUsers
            .Where(eu => !eu.Deleted && eu.Status == "Accepted" && eu.UserId == userId && !eu.Event!.Deleted)
            .Select(eu => eu.EventId)
            .ToListAsync();
        var ownEventIds = await context.Events
            .Where(e => !e.Deleted && e.CreatedBy.Id == userId)
            .Select(e => e.Id)
            .ToListAsync();
        var eventIds = myEventIds.Union(ownEventIds).ToList();

        var candidates = new Dictionary<string, (string UserName, string Reason)>(StringComparer.Ordinal);

        var eventMates = await context.EventUsers
            .AsNoTracking()
            .Where(eu => !eu.Deleted && eu.Status == "Accepted" && eu.UserId != null && eventIds.Contains(eu.EventId))
            .Select(eu => new { eu.UserId, eu.User!.UserName, EventName = eu.Event!.Name, eu.Event.Date })
            .ToListAsync();
        var organizers = await context.Events
            .AsNoTracking()
            .Where(e => !e.Deleted && eventIds.Contains(e.Id))
            .Select(e => new { UserId = e.CreatedBy.Id, e.CreatedBy.UserName, EventName = e.Name, e.Date })
            .ToListAsync();

        foreach (var mate in eventMates.Concat(organizers).OrderByDescending(m => m.Date))
        {
            if (mate.UserId is null || excluded.Contains(mate.UserId))
            {
                continue;
            }

            candidates.TryAdd(mate.UserId, (PublicDisplayName.From(mate.UserName, "OpenWish member"), UiText.Get("Web.FriendSuggestionEvent", mate.EventName)));
        }

        var myWishlistIds = await context.Wishlists
            .Where(w => !w.Deleted && w.OwnerId == userId)
            .Select(w => w.Id)
            .ToListAsync();
        var sharedWishlistIds = await context.WishlistPermissions
            .Where(p => !p.Deleted && p.UserId == userId && p.InvitationToken == null)
            .Select(p => p.WishlistId)
            .ToListAsync();
        var wishlistIds = myWishlistIds.Union(sharedWishlistIds).ToList();

        var collaborators = await context.WishlistPermissions
            .AsNoTracking()
            .Where(p => !p.Deleted && p.InvitationToken == null && wishlistIds.Contains(p.WishlistId) && !p.Wishlist!.Deleted)
            .Select(p => new { p.UserId, p.User!.UserName, WishlistName = p.Wishlist!.Name })
            .ToListAsync();
        var owners = await context.Wishlists
            .AsNoTracking()
            .Where(w => !w.Deleted && !w.IsArchived && sharedWishlistIds.Contains(w.Id))
            .Select(w => new { UserId = w.OwnerId, w.Owner!.UserName, WishlistName = w.Name })
            .ToListAsync();

        foreach (var mate in collaborators.Concat(owners))
        {
            if (string.IsNullOrWhiteSpace(mate.UserId) || excluded.Contains(mate.UserId))
            {
                continue;
            }

            candidates.TryAdd(mate.UserId, (PublicDisplayName.From(mate.UserName, "OpenWish member"), UiText.Get("Web.FriendSuggestionWishlist", mate.WishlistName)));
        }

        return candidates
            .OrderBy(c => c.Value.UserName, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .Select(c => new FriendSuggestionModel { UserId = c.Key, UserName = c.Value.UserName, Reason = c.Value.Reason })
            .ToList();
    }

    public async Task<bool> AreFriendsAsync(string userId, string otherUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(otherUserId, nameof(otherUserId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.Friends
            .AnyAsync(f =>
                ((f.UserId == userId && f.FriendUserId == otherUserId) ||
                (f.UserId == otherUserId && f.FriendUserId == userId)) &&
                !f.Deleted);
    }

    public async Task<bool> RemoveFriendAsync(string userId, string friendId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(friendId, nameof(friendId));

        // Find the friendship records in both directions (as friendship is reciprocal)
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var friendship1 = await context.Friends
            .FirstOrDefaultAsync(f => f.UserId == userId && f.FriendUserId == friendId && !f.Deleted);
        var friendship2 = await context.Friends
                .FirstOrDefaultAsync(f => f.UserId == friendId && f.FriendUserId == userId && !f.Deleted);

        if (friendship1 == null && friendship2 == null)
        {
            return false;
        }

        // Soft delete both friendship records
        if (friendship1 != null)
        {
            friendship1.Deleted = true;
            friendship1.UpdatedOn = DateTimeOffset.UtcNow;
        }

        if (friendship2 != null)
        {
            friendship2.Deleted = true;
            friendship2.UpdatedOn = DateTimeOffset.UtcNow;
        }

        // Circle membership, and the wishlist access it gave, ends with the friendship in both directions.
        // Everything is saved in one call so a failure cannot leave circle access behind.
        await CircleService.RemoveFromOwnerCirclesAsync(context, userId, friendId);
        await CircleService.RemoveFromOwnerCirclesAsync(context, friendId, userId);
        await context.SaveChangesAsync();
        return true;
    }

    public async Task<FriendRequestModel> SendFriendRequestAsync(string requesterId, string receiverId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requesterId, nameof(requesterId));
        ArgumentException.ThrowIfNullOrWhiteSpace(receiverId, nameof(receiverId));

        if (requesterId == receiverId)
        {
            throw new InvalidOperationException("You cannot send a friend request to yourself.");
        }

        // Check if they are already friends
        if (await AreFriendsAsync(requesterId, receiverId))
        {
            throw new InvalidOperationException("Users are already friends");
        }

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        if (!await context.Users.AnyAsync(user => user.Id == receiverId))
        {
            throw new KeyNotFoundException("The requested user could not be found.");
        }

        // Check for existing pending requests
        var existingRequest = await context.FriendRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(fr =>
                (fr.RequesterId == requesterId && fr.ReceiverId == receiverId ||
                fr.RequesterId == receiverId && fr.ReceiverId == requesterId) &&
                fr.Status == "Pending" && !fr.Deleted);

        if (existingRequest != null)
        {
            throw new InvalidOperationException("A friend request already exists between these users");
        }

        // Look for previously created but rejected or completed request
        var previousRequest = await context.FriendRequests
                .FirstOrDefaultAsync(fr =>
                    fr.RequesterId == requesterId && fr.ReceiverId == receiverId &&
                    (fr.Status == "Rejected" || fr.Status == "Accepted" || fr.Deleted));

        if (previousRequest != null)
        {
            // Reuse the existing request record
            previousRequest.Status = "Pending";
            previousRequest.RequestDate = DateTimeOffset.UtcNow;
            previousRequest.UpdatedOn = DateTimeOffset.UtcNow;
            previousRequest.Deleted = false;

            await context.SaveChangesAsync();
            return previousRequest.ToModel();
        }

        // Create new request
        var newRequest = new FriendRequest
        {
            RequesterId = requesterId,
            ReceiverId = receiverId,
            RequestDate = DateTimeOffset.UtcNow,
            Status = "Pending",
            CreatedOn = DateTimeOffset.UtcNow,
            UpdatedOn = DateTimeOffset.UtcNow
        };

        context.FriendRequests.Add(newRequest);
        await context.SaveChangesAsync();

        return newRequest.ToModel();
    }

    public async Task<IEnumerable<FriendRequestModel>> GetReceivedFriendRequestsAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var requests = await context.FriendRequests
            .AsNoTracking()
            .Include(fr => fr.Requester)
            .Where(fr => fr.ReceiverId == userId && fr.Status == "Pending" && !fr.Deleted)
            .ToListAsync();

        return requests.Select(entity => entity.ToModel()).ToList();
    }

    public async Task<IEnumerable<FriendRequestModel>> GetSentFriendRequestsAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var requests = await context.FriendRequests
            .AsNoTracking()
            .Include(fr => fr.Receiver)
            .Where(fr => fr.RequesterId == userId && fr.Status == "Pending" && !fr.Deleted)
            .ToListAsync();

        return requests.Select(entity => entity.ToModel()).ToList();
    }

    public async Task<bool> AcceptFriendRequestAsync(int requestId, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = await context.FriendRequests
            .FirstOrDefaultAsync(fr => fr.Id == requestId && fr.ReceiverId == userId && fr.Status == "Pending" && !fr.Deleted);

        if (request == null)
        {
            return false;
        }

        // Update request status
        request.Status = "Accepted";
        request.UpdatedOn = DateTimeOffset.UtcNow;

        // Check for existing friendship records (including soft-deleted ones)
        var existingFriendship1 = await context.Friends
                .FirstOrDefaultAsync(f => f.UserId == request.RequesterId && f.FriendUserId == request.ReceiverId);
        var existingFriendship2 = await context.Friends
                .FirstOrDefaultAsync(f => f.UserId == request.ReceiverId && f.FriendUserId == request.RequesterId);

        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Reactivate or create first friendship record
        if (existingFriendship1 != null)
        {
            // Reactivate existing record
            existingFriendship1.Deleted = false;
            existingFriendship1.UpdatedOn = now;
            existingFriendship1.FriendshipDate = now;
        }
        else
        {
            // Create new record
            var friendship1 = new Friend
            {
                UserId = request.RequesterId,
                FriendUserId = request.ReceiverId,
                FriendshipDate = now,
                CreatedOn = now,
                UpdatedOn = now
            };
            context.Friends.Add(friendship1);
        }

        // Reactivate or create second friendship record
        if (existingFriendship2 != null)
        {
            // Reactivate existing record
            existingFriendship2.Deleted = false;
            existingFriendship2.UpdatedOn = now;
            existingFriendship2.FriendshipDate = now;
        }
        else
        {
            // Create new record
            var friendship2 = new Friend
            {
                UserId = request.ReceiverId,
                FriendUserId = request.RequesterId,
                FriendshipDate = now,
                CreatedOn = now,
                UpdatedOn = now
            };
            context.Friends.Add(friendship2);
        }

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> RejectFriendRequestAsync(int requestId, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = await context.FriendRequests
            .FirstOrDefaultAsync(fr => fr.Id == requestId && fr.ReceiverId == userId && fr.Status == "Pending" && !fr.Deleted);

        if (request == null)
        {
            return false;
        }

        // Update request status
        request.Status = "Rejected";
        request.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> CancelFriendRequestAsync(int requestId, string requesterId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requesterId, nameof(requesterId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = await context.FriendRequests
            .FirstOrDefaultAsync(fr => fr.Id == requestId && fr.RequesterId == requesterId && fr.Status == "Pending" && !fr.Deleted);

        if (request == null)
        {
            return false;
        }

        request.Status = "Cancelled";
        request.Deleted = true;
        request.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<FriendRequestModel> ResendFriendRequestAsync(int requestId, string requesterId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requesterId, nameof(requesterId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = await context.FriendRequests
            .FirstOrDefaultAsync(fr => fr.Id == requestId && fr.RequesterId == requesterId && fr.Status == "Pending" && !fr.Deleted)
            ?? throw new KeyNotFoundException($"Friend request {requestId} not found or cannot be resent");

        request.RequestDate = DateTimeOffset.UtcNow;
        request.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return request.ToModel();
    }

    public async Task<bool> SendFriendInviteByEmailAsync(string senderUserId, string emailAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(senderUserId, nameof(senderUserId));
        ArgumentException.ThrowIfNullOrWhiteSpace(emailAddress, nameof(emailAddress));

        emailAddress = emailAddress.Trim();
        // Validate email format
        if (!IsValidEmail(emailAddress))
        {
            throw new ArgumentException("Please provide a valid email address.");
        }

        // Check if the user already exists
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var normalizedEmail = NormalizeEmailForComparison(emailAddress);
        var existingUser = await context.Users
                .FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail);

        if (existingUser != null)
        {
            var obsoleteInvites = await context.PendingFriendInvites
                .Where(pfi => pfi.SenderUserId == senderUserId &&
                    pfi.Email.ToUpper() == normalizedEmail && pfi.Status == "Pending" && !pfi.Deleted)
                .ToListAsync();
            foreach (var invite in obsoleteInvites)
            {
                invite.Status = "Cancelled";
                invite.Deleted = true;
                invite.UpdatedOn = DateTimeOffset.UtcNow;
            }
            await context.SaveChangesAsync();

            // A registered recipient needs a request, even if their old registration link is still pending.
            await SendFriendRequestAsync(senderUserId, existingUser.Id);
            return true;
        }

        // Serialize sends across web instances before looking up or reserving an invite.
        // Holding the transaction through delivery keeps a failed send out of the pending list.
        await using var transaction = context.Database.IsRelational()
            ? await context.Database.BeginTransactionAsync()
            : null;
        var requestedAt = transaction == null
            ? DateTimeOffset.UtcNow
            : await context.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync();
        if (transaction != null)
        {
            var lockKey = $"{senderUserId}|{normalizedEmail}";
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))");
        }

        // Send invitation email using the application email sender
        var sender = await context.Users.FirstOrDefaultAsync(u => u.Id == senderUserId);
        if (sender == null)
        {
            return false;
        }

        // Check for existing pending invite to this email
        var existingInvite = await context.PendingFriendInvites
            .FirstOrDefaultAsync(pfi => pfi.SenderUserId == senderUserId &&
                pfi.Email.ToUpper() == normalizedEmail && pfi.Status == "Pending" && !pfi.Deleted);

        if (existingInvite != null)
        {
            if (existingInvite.InviteDate >= requestedAt)
            {
                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
                return true;
            }

            // Update existing invite instead of creating new one
            existingInvite.InviteDate = transaction == null
                ? DateTimeOffset.UtcNow
                : await context.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync();
            existingInvite.UpdatedOn = DateTimeOffset.UtcNow;
        }
        else
        {
            // Check if there's a previously cancelled/deleted invite
            var previousInvite = await context.PendingFriendInvites
                .FirstOrDefaultAsync(pfi => pfi.SenderUserId == senderUserId &&
                    pfi.Email.ToUpper() == normalizedEmail && (pfi.Deleted || pfi.Status != "Pending"));

            if (previousInvite != null)
            {
                // Reactivate the previous invite
                previousInvite.Deleted = false;
                previousInvite.Status = "Pending";
                previousInvite.InviteDate = transaction == null
                    ? DateTimeOffset.UtcNow
                    : await context.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync();
                previousInvite.UpdatedOn = DateTimeOffset.UtcNow;
            }
            else
            {
                // Create new pending friend invite record
                var pendingInvite = new PendingFriendInvite
                {
                    SenderUserId = senderUserId,
                    Email = emailAddress,
                    InviteDate = transaction == null
                        ? DateTimeOffset.UtcNow
                        : await context.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(),
                    Status = "Pending",
                    CreatedOn = DateTimeOffset.UtcNow,
                    UpdatedOn = DateTimeOffset.UtcNow
                };
                context.PendingFriendInvites.Add(pendingInvite);
            }
        }

        // Generate an invite link using the configured BaseUri that includes both email and sender ID
        var baseUri = _baseUri?.TrimEnd('/') ?? "";
        var inviteData = $"{emailAddress}|{senderUserId}";

        // Ensure proper path format with leading slash but avoiding double slashes
        var registerPath = baseUri.EndsWith("/") ? "Account/Register" : "/Account/Register";
        var inviteLink = $"{baseUri}{registerPath}?invite={Uri.EscapeDataString(inviteData)}";

        if (transaction != null)
        {
            await context.SaveChangesAsync();
        }
        await _emailSender.SendFriendInviteEmailAsync(emailAddress, sender.UserName ?? sender.Email ?? "A friend", inviteLink);
        if (transaction == null)
        {
            await context.SaveChangesAsync();
        }
        if (transaction != null)
        {
            await transaction.CommitAsync();
        }

        await _notificationService.CreateNotificationAsync(
            senderUserId,
            senderUserId,  // Target user is the sender (to track sent invites)
            "Friend Invitation Sent",
            $"You've sent a friend invitation to {emailAddress}. They'll receive an email with instructions to join OpenWish.",
            "FriendInvite",
            text: new NotificationText("FriendInvitation", emailAddress));

        return true;
    }

    public async Task<bool> SendFriendInvitesByEmailAsync(string senderUserId, IEnumerable<string> emailAddresses)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(senderUserId, nameof(senderUserId));
        ArgumentNullException.ThrowIfNull(emailAddresses);
        var addresses = emailAddresses.ToList();
        if (addresses.Count > MaxInvitesPerBatch)
        {
            throw new ArgumentException(
                $"A maximum of {MaxInvitesPerBatch} invitations can be sent at once.", nameof(emailAddresses));
        }

        bool allSucceeded = true;
        var processedAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var email in addresses)
        {
            var address = email?.Trim() ?? "";
            if (!processedAddresses.Add(address))
            {
                continue;
            }

            try
            {
                var success = await SendFriendInviteByEmailAsync(senderUserId, address);
                if (!success)
                {
                    allSucceeded = false;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                _logger.LogWarning(ex, "Unable to send one address from a friend invitation batch.");
                allSucceeded = false;
            }
        }
        return allSucceeded;
    }

    public Task<IEnumerable<ApplicationUserModel>> SearchUsersAsync(string searchTerm, string currentUserId, int maxResults = 10)
    {
        // Username search functionality removed for security/privacy reasons
        return Task.FromResult<IEnumerable<ApplicationUserModel>>(Array.Empty<ApplicationUserModel>());
    }

    public async Task<bool> CreateFriendshipFromInviteAsync(string newUserId, string inviterUserId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newUserId, nameof(newUserId));
        ArgumentException.ThrowIfNullOrWhiteSpace(inviterUserId, nameof(inviterUserId));

        // Check if both users exist
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var newUser = await context.Users.FindAsync(newUserId);
        var inviter = await context.Users.FindAsync(inviterUserId);

        // Registration completes its invitation before the address is confirmed. Once the address is confirmed,
        // or claimed by its owner through a verified sign-in, an invitation can no longer befriend the account.
        if (newUser == null || inviter == null || string.IsNullOrWhiteSpace(newUser.Email) || newUser.EmailConfirmed)
        {
            return false;
        }

        var normalizedEmail = NormalizeEmailForComparison(newUser.Email);
        var pendingInvite = await context.PendingFriendInvites
            .FirstOrDefaultAsync(pfi =>
                pfi.SenderUserId == inviterUserId &&
                pfi.Email.ToUpper() == normalizedEmail &&
                pfi.Status == "Pending" &&
                !pfi.Deleted);

        if (pendingInvite == null)
        {
            return false;
        }

        // Check if they are already active friends
        var existingActiveFriendship = await context.Friends
                .AnyAsync(f =>
                    ((f.UserId == newUserId && f.FriendUserId == inviterUserId) ||
                     (f.UserId == inviterUserId && f.FriendUserId == newUserId)) &&
                    !f.Deleted);

        if (existingActiveFriendship)
        {
            pendingInvite.Status = "Accepted";
            pendingInvite.UpdatedOn = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
            return true;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Check for existing friendship records (including soft-deleted ones)
        var existingFriendship1 = await context.Friends
                .FirstOrDefaultAsync(f => f.UserId == newUserId && f.FriendUserId == inviterUserId);
        var existingFriendship2 = await context.Friends
                .FirstOrDefaultAsync(f => f.UserId == inviterUserId && f.FriendUserId == newUserId);

        // Reactivate or create first friendship record
        if (existingFriendship1 != null)
        {
            // Reactivate existing record
            existingFriendship1.Deleted = false;
            existingFriendship1.UpdatedOn = now;
            existingFriendship1.FriendshipDate = now;
        }
        else
        {
            // Create new record
            var friendship1 = new Friend
            {
                UserId = newUserId,
                FriendUserId = inviterUserId,
                FriendshipDate = now,
                CreatedOn = now,
                UpdatedOn = now
            };
            context.Friends.Add(friendship1);
        }

        // Reactivate or create second friendship record
        if (existingFriendship2 != null)
        {
            // Reactivate existing record
            existingFriendship2.Deleted = false;
            existingFriendship2.UpdatedOn = now;
            existingFriendship2.FriendshipDate = now;
        }
        else
        {
            // Create new record
            var friendship2 = new Friend
            {
                UserId = inviterUserId,
                FriendUserId = newUserId,
                FriendshipDate = now,
                CreatedOn = now,
                UpdatedOn = now
            };
            context.Friends.Add(friendship2);
        }

        // Mark any pending invite as accepted
        pendingInvite.Status = "Accepted";
        pendingInvite.UpdatedOn = DateTimeOffset.UtcNow;

        // Saving against the account's concurrency stamp fails if it was confirmed or claimed after it was read,
        // so a claim that ends the account's friendships cannot miss one this invitation adds.
        newUser.ConcurrencyStamp = Guid.NewGuid().ToString();
        try
        {
            await context.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }

        await _notificationService.CreateNotificationAsync(
            newUserId,
            inviterUserId,
            "Friend Invitation Accepted",
            $"{newUser.UserName ?? newUser.Email} has joined OpenWish and is now your friend.",
            "FriendAccept",
            text: new NotificationText("FriendAccepted", newUser.UserName ?? newUser.Email));
        return true;
    }

    internal static string NormalizeEmailForComparison(string email) => email.ToUpperInvariant();

    public async Task<IEnumerable<PendingFriendInviteModel>> GetPendingFriendInvitesAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var pendingInvites = await context.PendingFriendInvites
            .AsNoTracking()
            .Include(pfi => pfi.Sender)
            .Where(pfi => pfi.SenderUserId == userId && pfi.Status == "Pending" && !pfi.Deleted)
            .OrderByDescending(pfi => pfi.InviteDate)
            .ToListAsync();

        return pendingInvites.Select(entity => entity.ToModel()).ToList();
    }

    public async Task<bool> AcceptFriendRequestByPublicIdAsync(string requestPublicId, string userId)
    {
        var requestId = await FindFriendRequestIdAsync(requestPublicId);
        return requestId.HasValue && await AcceptFriendRequestAsync(requestId.Value, userId);
    }

    public async Task<bool> RejectFriendRequestByPublicIdAsync(string requestPublicId, string userId)
    {
        var requestId = await FindFriendRequestIdAsync(requestPublicId);
        return requestId.HasValue && await RejectFriendRequestAsync(requestId.Value, userId);
    }

    public async Task<bool> CancelFriendRequestByPublicIdAsync(string requestPublicId, string requesterId)
    {
        var requestId = await FindFriendRequestIdAsync(requestPublicId);
        return requestId.HasValue && await CancelFriendRequestAsync(requestId.Value, requesterId);
    }

    public async Task<FriendRequestModel> ResendFriendRequestByPublicIdAsync(string requestPublicId, string requesterId)
    {
        var requestId = await FindFriendRequestIdAsync(requestPublicId)
            ?? throw new KeyNotFoundException($"Friend request {requestPublicId} not found or cannot be resent");
        return await ResendFriendRequestAsync(requestId, requesterId);
    }

    public async Task<bool> CancelPendingFriendInviteByPublicIdAsync(string invitePublicId, string userId)
    {
        var inviteId = await FindPendingFriendInviteIdAsync(invitePublicId);
        return inviteId.HasValue && await CancelPendingFriendInviteAsync(inviteId.Value, userId);
    }

    public async Task<bool> ResendPendingFriendInviteByPublicIdAsync(string invitePublicId, string userId)
    {
        var inviteId = await FindPendingFriendInviteIdAsync(invitePublicId);
        return inviteId.HasValue && await ResendPendingFriendInviteAsync(inviteId.Value, userId);
    }

    // Ownership and state checks stay in the internal-key operations these lookups delegate to.
    private async Task<int?> FindFriendRequestIdAsync(string requestPublicId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.FriendRequests
            .Where(fr => fr.PublicId == requestPublicId && !fr.Deleted)
            .Select(fr => (int?)fr.Id)
            .SingleOrDefaultAsync();
    }

    private async Task<int?> FindPendingFriendInviteIdAsync(string invitePublicId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.PendingFriendInvites
            .Where(pfi => pfi.PublicId == invitePublicId && !pfi.Deleted)
            .Select(pfi => (int?)pfi.Id)
            .SingleOrDefaultAsync();
    }

    public async Task<bool> CancelPendingFriendInviteAsync(int inviteId, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var invite = await context.PendingFriendInvites
            .FirstOrDefaultAsync(pfi => pfi.Id == inviteId && pfi.SenderUserId == userId &&
                pfi.Status == "Pending" && !pfi.Deleted);

        if (invite == null)
        {
            return false;
        }

        invite.Status = "Cancelled";
        invite.Deleted = true;
        invite.UpdatedOn = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> ResendPendingFriendInviteAsync(int inviteId, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId, nameof(userId));

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var invite = await context.PendingFriendInvites
            .Include(pfi => pfi.Sender)
            .FirstOrDefaultAsync(pfi => pfi.Id == inviteId && pfi.SenderUserId == userId && pfi.Status == "Pending" && !pfi.Deleted);

        if (invite == null)
        {
            return false;
        }

        // Update invite date
        invite.InviteDate = DateTimeOffset.UtcNow;
        invite.UpdatedOn = DateTimeOffset.UtcNow;

        // Resend the email
        var baseUri = _baseUri?.TrimEnd('/') ?? "";
        var inviteData = $"{invite.Email}|{userId}";
        var registerPath = baseUri.EndsWith("/") ? "Account/Register" : "/Account/Register";
        var inviteLink = $"{baseUri}{registerPath}?invite={Uri.EscapeDataString(inviteData)}";

        var senderName = invite.Sender?.UserName ?? invite.Sender?.Email ?? "A friend";
        await _emailSender.SendFriendInviteEmailAsync(invite.Email, senderName, inviteLink);
        await context.SaveChangesAsync();

        return true;
    }

    private static bool IsValidEmail(string email)
    {
        try
        {
            var addr = new System.Net.Mail.MailAddress(email);
            return addr.Address == email;
        }
        catch
        {
            return false;
        }
    }
}