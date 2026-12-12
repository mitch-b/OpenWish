using System.Globalization;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;

namespace OpenWish.Shared.Dashboard;

public enum DashboardWelcomeKind
{
    FirstRun,
    Invitation,
    UpcomingEvent,
    FriendRequest,
    CaughtUp,
    Unavailable
}

public sealed record DashboardAction(string Text, string Href, string Icon);

/// <summary>
/// The dashboard's opening message. New accounts get the full welcome; returning people get one
/// sentence about the most relevant thing waiting for them, so the dashboard stays out of the way.
/// </summary>
public sealed record DashboardWelcome
{
    public const int UpcomingWindowDays = 30;
    public const string Tagline = "Save ideas, check plans, and keep surprises private.";

    public required DashboardWelcomeKind Kind { get; init; }
    public required string Headline { get; init; }
    public required string Message { get; init; }
    public string Icon { get; init; } = "gift";
    public DashboardAction? PrimaryAction { get; init; }
    public DashboardAction? SecondaryAction { get; init; }

    public bool IsFirstRun => Kind == DashboardWelcomeKind.FirstRun;

    public static DashboardWelcome Unavailable => new()
    {
        Kind = DashboardWelcomeKind.Unavailable,
        Headline = UiText.Get("Dashboard.WelcomeBack"),
        Message = UiText.Get("Dashboard.Tagline")
    };

    public static DashboardWelcome Create(
        string? userId,
        IReadOnlyCollection<WishlistModel>? wishlists,
        IReadOnlyCollection<EventModel>? events,
        IReadOnlyCollection<EventUserModel>? pendingInvitations,
        IReadOnlyCollection<FriendRequestModel>? friendRequests,
        DateTimeOffset now)
    {
        // A partial load can't rule out a higher-priority message, so don't claim anything.
        if (wishlists is null || events is null || pendingInvitations is null || friendRequests is null)
        {
            return Unavailable;
        }

        if (wishlists.Count == 0 && events.Count == 0)
        {
            return CreateFirstRun(pendingInvitations);
        }

        if (pendingInvitations.Count > 0)
        {
            return CreateInvitation(pendingInvitations, now);
        }

        var nextEvent = GetUpcomingEvents(events, now).FirstOrDefault();
        if (nextEvent is not null)
        {
            return CreateUpcomingEvent(nextEvent, userId, now);
        }

        if (friendRequests.Count > 0)
        {
            return CreateFriendRequest(friendRequests);
        }

        return CreateCaughtUp(wishlists, events, now);
    }

    /// <summary>
    /// Events from today through the next <see cref="UpcomingWindowDays"/> days, soonest first.
    /// Days are counted on the event's own calendar so a date-only event stays upcoming all day.
    /// </summary>
    public static IEnumerable<EventModel> GetUpcomingEvents(IEnumerable<EventModel> events, DateTimeOffset now) =>
        events
            .Where(evt => evt is not null && GetDaysUntil(evt.Date, now) is >= 0 and <= UpcomingWindowDays)
            .OrderBy(evt => evt.Date);

    public static int GetDaysUntil(DateTimeOffset date, DateTimeOffset now) =>
        (date.Date - now.ToOffset(date.Offset).Date).Days;

    public static string DescribeWhen(DateTimeOffset date, DateTimeOffset now) =>
        GetDaysUntil(date, now) switch
        {
            0 => UiText.Get("Relative.Today"),
            1 => UiText.Get("Relative.Tomorrow"),
            var days => UiText.Plural("Relative.InDays", days)
        };

    private static DashboardWelcome CreateFirstRun(IReadOnlyCollection<EventUserModel> invitations)
    {
        var headline = UiText.Get("Dashboard.FirstRun");
        var createWishlist = new DashboardAction(UiText.Get("Web.CreateAWishlist"), "/wishlists/new", "plus-lg");

        if (invitations.Count == 1)
        {
            var invitation = invitations.First();
            return new DashboardWelcome
            {
                Kind = DashboardWelcomeKind.FirstRun,
                Headline = headline,
                Message = UiText.Get("Dashboard.FirstInvite", GetEventName(invitation.Event)),
                PrimaryAction = new DashboardAction(UiText.Get("Dashboard.ReviewInvite"), GetInvitationHref(invitation), "envelope"),
                SecondaryAction = createWishlist
            };
        }

        if (invitations.Count > 1)
        {
            return new DashboardWelcome
            {
                Kind = DashboardWelcomeKind.FirstRun,
                Headline = headline,
                Message = UiText.Get("Dashboard.FirstInvites", invitations.Count),
                PrimaryAction = new DashboardAction(UiText.Get("Dashboard.ReviewInvites"), "/events", "envelope"),
                SecondaryAction = createWishlist
            };
        }

        return new DashboardWelcome
        {
            Kind = DashboardWelcomeKind.FirstRun,
            Headline = headline,
            Message = UiText.Get("Dashboard.Tagline"),
            PrimaryAction = createWishlist with { Text = UiText.Get("Dashboard.CreateFirstWishlist") },
            SecondaryAction = new DashboardAction(UiText.Get("Dashboard.StartExchange"), "/events/new", "gift")
        };
    }

    private static DashboardWelcome CreateInvitation(IReadOnlyCollection<EventUserModel> invitations, DateTimeOffset now)
    {
        if (invitations.Count > 1)
        {
            return new DashboardWelcome
            {
                Kind = DashboardWelcomeKind.Invitation,
                Icon = "envelope",
                Headline = UiText.Get("Dashboard.Invites", invitations.Count),
                Message = UiText.Get("Dashboard.InvitesDetail"),
                PrimaryAction = new DashboardAction(UiText.Get("Dashboard.ReviewInvites"), "/events", "envelope")
            };
        }

        var invitation = invitations.First();
        var datePrefix = invitation.Event is { } evt && GetDaysUntil(evt.Date, now) >= 0
            ? UiText.Get("Dashboard.InviteDate", DescribeDate(evt.Date, now))
            : string.Empty;

        return new DashboardWelcome
        {
            Kind = DashboardWelcomeKind.Invitation,
            Icon = "envelope",
            Headline = UiText.Get("Dashboard.Invite", GetEventName(invitation.Event)),
            Message = datePrefix + UiText.Get("Dashboard.InviteDetail"),
            PrimaryAction = new DashboardAction(UiText.Get("Dashboard.ReviewInvite"), GetInvitationHref(invitation), "envelope")
        };
    }

    private static DashboardWelcome CreateUpcomingEvent(EventModel evt, string? userId, DateTimeOffset now)
    {
        string message;
        if (evt.IsGiftExchange && evt.NamesDrawnOn.HasValue)
        {
            var budget = evt.Budget is > 0
                ? UiText.Get("Dashboard.DrawBudget", UiText.Money(evt.Budget.Value, evt.BudgetCurrency))
                : string.Empty;
            message = UiText.Get("Dashboard.DrawReady", budget);
        }
        else if (evt.IsGiftExchange && IsOrganizer(evt, userId))
        {
            message = UiText.Get("Dashboard.DrawOrganizer");
        }
        else if (evt.IsGiftExchange)
        {
            message = UiText.Get("Dashboard.DrawParticipant");
        }
        else
        {
            message = UiText.Get("Dashboard.EventDetail");
        }

        return new DashboardWelcome
        {
            Kind = DashboardWelcomeKind.UpcomingEvent,
            Icon = "calendar-event",
            Headline = UiText.Get("Dashboard.UpcomingEvent", GetEventName(evt), DescribeWhen(evt.Date, now)),
            Message = message,
            PrimaryAction = new DashboardAction(UiText.Get("Dashboard.OpenEvent"), GetEventHref(evt), "calendar-event")
        };
    }

    private static DashboardWelcome CreateFriendRequest(IReadOnlyCollection<FriendRequestModel> requests)
    {
        if (requests.Count > 1)
        {
            return new DashboardWelcome
            {
                Kind = DashboardWelcomeKind.FriendRequest,
                Icon = "person-plus",
                Headline = UiText.Get("Dashboard.FriendRequests", requests.Count),
                Message = UiText.Get("Dashboard.FriendRequestsDetail"),
                PrimaryAction = new DashboardAction(UiText.Get("Dashboard.ReviewRequests"), "/friends?section=requests", "person-plus")
            };
        }

        var requester = requests.First()?.Requester?.UserName?.Trim();
        return new DashboardWelcome
        {
            Kind = DashboardWelcomeKind.FriendRequest,
            Icon = "person-plus",
            Headline = string.IsNullOrEmpty(requester)
                ? UiText.Get("Dashboard.FriendRequest")
                : UiText.Get("Dashboard.FriendRequestNamed", requester),
            Message = UiText.Get("Dashboard.FriendRequestDetail"),
            PrimaryAction = new DashboardAction(UiText.Get("Dashboard.ReviewRequest"), "/friends?section=requests", "person-plus")
        };
    }

    private static DashboardWelcome CreateCaughtUp(
        IReadOnlyCollection<WishlistModel> wishlists,
        IReadOnlyCollection<EventModel> events,
        DateTimeOffset now)
    {
        var headline = UiText.Get("Dashboard.CaughtUp");

        var laterEvent = events
            .Where(evt => evt is not null && GetDaysUntil(evt.Date, now) > UpcomingWindowDays)
            .OrderBy(evt => evt.Date)
            .FirstOrDefault();

        if (laterEvent is not null)
        {
            return new DashboardWelcome
            {
                Kind = DashboardWelcomeKind.CaughtUp,
                Icon = "check-circle",
                Headline = headline,
                Message = UiText.Get("Dashboard.NextEvent", GetEventName(laterEvent), DescribeDate(laterEvent.Date, now))
            };
        }

        if (wishlists.Count == 0)
        {
            return new DashboardWelcome
            {
                Kind = DashboardWelcomeKind.CaughtUp,
                Icon = "check-circle",
                Headline = headline,
                Message = UiText.Get("Dashboard.CreateWishlistDetail"),
                PrimaryAction = new DashboardAction(UiText.Get("Web.CreateAWishlist"), "/wishlists/new", "plus-lg")
            };
        }

        var ideaCount = wishlists.Sum(GetItemCount);
        var ideas = UiText.Plural("Count.Ideas", ideaCount);
        var message = (wishlists.Count, ideaCount) switch
        {
            (1, 0) => UiText.Get("Dashboard.FirstIdea"),
            (1, _) => UiText.Get("Dashboard.IdeasInList", ideas),
            (var count, 0) => UiText.Get("Dashboard.EmptyWishlists", count),
            var (count, _) => UiText.Get("Dashboard.IdeasInLists", count, ideas)
        };

        return new DashboardWelcome
        {
            Kind = DashboardWelcomeKind.CaughtUp,
            Icon = "check-circle",
            Headline = headline,
            Message = message
        };
    }

    private static string DescribeDate(DateTimeOffset date, DateTimeOffset now) =>
        GetDaysUntil(date, now) switch
        {
            0 => UiText.Get("Relative.Today"),
            1 => UiText.Get("Relative.Tomorrow"),
            _ when date.Year == now.ToOffset(date.Offset).Year =>
                UiText.Get("Dashboard.OnDate", date.ToString(UiText.Get("Date.MonthDay"), CultureInfo.CurrentCulture)),
            _ => UiText.Get("Dashboard.OnDate", date.ToString(UiText.Get("Date.LongDate"), CultureInfo.CurrentCulture))
        };

    private static int GetItemCount(WishlistModel? wishlist) =>
        wishlist is null ? 0 : wishlist.ItemCount > 0 ? wishlist.ItemCount : wishlist.Items?.Count ?? 0;

    private static bool IsOrganizer(EventModel evt, string? userId) =>
        !string.IsNullOrWhiteSpace(userId) &&
        string.Equals(evt.CreatedBy?.Id, userId, StringComparison.Ordinal);

    private static string GetEventName(EventModel? evt) =>
        string.IsNullOrWhiteSpace(evt?.Name) ? UiText.Get("Dashboard.EventNameFallback") : evt.Name.Trim();

    private static string GetEventHref(EventModel evt) =>
        string.IsNullOrWhiteSpace(evt.PublicId) ? "/events" : $"/events/{Uri.EscapeDataString(evt.PublicId)}";

    private static string GetInvitationHref(EventUserModel invitation) =>
        invitation.Event is { } evt ? GetEventHref(evt) : "/events";
}