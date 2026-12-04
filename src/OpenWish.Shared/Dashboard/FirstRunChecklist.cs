using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Dashboard;

public sealed record FirstRunChecklistStep(string Key, string Title, string Description, string Href, string ActionText, bool IsDone);

/// <summary>The dismissible "get started" checklist shown on a new account's dashboard.</summary>
public sealed record FirstRunChecklist(bool HasWishlist, bool HasIdea, bool HasFriend, bool HasEvent, bool IsDismissed)
{
    public static readonly FirstRunChecklist Hidden = new(true, true, true, true, true);

    public IReadOnlyList<FirstRunChecklistStep> Steps =>
    [
        new("wishlist", UiText.Get("Web.CreateAWishlist"), UiText.Get("Checklist.CreateWishlistHint"), "/wishlists/new", UiText.Get("Web.CreateWishlist"), HasWishlist),
        new("idea", UiText.Get("Checklist.FirstIdea"), UiText.Get("Checklist.FirstIdeaHint"), "/add", UiText.Get("Checklist.AddIdea"), HasIdea),
        new("friend", UiText.Get("Web.AddAFriend"), UiText.Get("Checklist.AddFriendHint"), "/friends?section=invite", UiText.Get("Web.FindFriends"), HasFriend),
        new("event", UiText.Get("Checklist.JoinEvent"), UiText.Get("Checklist.JoinEventHint"), "/events/new", UiText.Get("Checklist.CreateEvent"), HasEvent)
    ];

    public int CompletedCount => Steps.Count(step => step.IsDone);

    public bool IsComplete => CompletedCount == Steps.Count;

    /// <summary>Hidden once dismissed or once every step is done, so it never nags an established account.</summary>
    public bool IsVisible => !IsDismissed && !IsComplete;
}