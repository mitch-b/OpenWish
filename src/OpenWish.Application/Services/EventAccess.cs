using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;

namespace OpenWish.Application.Services;

/// <summary>Shared event ownership, membership, and participant helpers used by the event services.</summary>
internal static class EventAccess
{
    internal static bool IsEventOwner(Event eventEntity, string userId) =>
        string.Equals(eventEntity.CreatedBy?.Id, userId, StringComparison.Ordinal);

    internal static bool IsEventMember(Event eventEntity, string userId)
    {
        if (IsEventOwner(eventEntity, userId))
        {
            return true;
        }

        return eventEntity.EventUsers.Any(eu =>
            !eu.Deleted &&
            eu.Status == "Accepted" &&
            string.Equals(eu.UserId, userId, StringComparison.Ordinal));
    }

    internal static bool IsPendingInvitee(Event eventEntity, string userId) =>
        eventEntity.EventUsers.Any(eu =>
            !eu.Deleted &&
            eu.Status == "Pending" &&
            string.Equals(eu.UserId, userId, StringComparison.Ordinal));

    internal static void ValidateEventCreatorPermission(Event eventEntity, string userId)
    {
        if (eventEntity.CreatedBy.Id != userId)
        {
            throw new UnauthorizedAccessException("Only the event creator can perform this action");
        }
    }

    internal static string? NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

    // Serializes reveal and reset on the event row so neither can act on a stale check.
    internal static async Task<IDbContextTransaction?> LockEventRowAsync(ApplicationDbContext context, int eventId)
    {
        if (!context.Database.IsRelational())
        {
            return null;
        }

        var transaction = await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"Events\" WHERE \"Id\" = {eventId} FOR UPDATE");
        return transaction;
    }

    internal static NotificationActionModel BuildEventInvitationAction(string eventPublicId, int eventUserId)
    {
        var action = new NotificationActionModel
        {
            Type = "EventInvitation",
            NavigateTo = $"/events/{eventPublicId}",
            Options = new List<NotificationActionOptionModel>
            {
                new() { Key = "accept", Label = "Accept", IsPrimary = true },
                new() { Key = "decline", Label = "Decline" }
            }
        };

        action.Parameters["eventPublicId"] = eventPublicId;
        action.Parameters["eventUserId"] = eventUserId.ToString(CultureInfo.InvariantCulture);
        return action;
    }
}