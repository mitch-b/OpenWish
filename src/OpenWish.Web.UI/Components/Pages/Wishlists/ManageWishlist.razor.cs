using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Web.UI.Components.Shared;
using OpenWish.Web.UI.Components.Wishlist;

namespace OpenWish.Web.UI.Components.Pages.Wishlists;

public partial class ManageWishlist
{
    private static PageSection[] Sections =>
    [
        new("details", UiText.Get("Web.WishlistDetails"), "gear"),
        new("sharing", UiText.Get("Web.SharingSection"), "people"),
        new("event", UiText.Get("Web.EventConnection"), "calendar-event"),
        new("delete", UiText.Get("Web.DeleteWishlist"), "trash"),
    ];

    [SupplyParameterFromQuery(Name = "section")] public string? Section { get; set; }
    private string ActiveSection => Sections.FirstOrDefault(item => item.Id == Section)?.Id ?? "details";

    [Parameter]
    public string WishlistId { get; set; } = string.Empty;

    private WishlistModel? _wishlist;
    private WishlistDeleteDialog _deleteDialog = null!;
    private bool _savingDetails;
    private string? _publicLink;
    private string? _publicLinkFeedback;
    private bool _publicLinkBusy;
    private bool _confirmReplaceLink;
    private string? _detailsStatusMessage;
    private string? _detailsErrorMessage;
    private bool _isDeleting;
    private string? _deleteErrorMessage;
    private string? _currentUserId;
    private bool _isOwner;
    private bool _loadingWishlist = true;
    private string? _loadErrorMessage;
    private List<EventModel> _availableEvents = [];
    private EventModel? _attachedEvent;
    private string? _selectedEventId;
    private bool _eventBusy;
    private bool _loadingEvents;
    private string? _eventLoadErrorMessage;
    private string? _eventStatusMessage;
    private string? _eventErrorMessage;

    // Friends with access
    private List<ApplicationUserModel> _friendsWithAccess = [];
    private List<ApplicationUserModel> _allFriends = [];
    private List<ApplicationUserModel> _availableFriendsToShare = [];
    private bool _loadingFriendsWithAccess = true;
    private bool _loadingAvailableFriends;
    private string? _friendsLoadErrorMessage;
    private string? _availableFriendsLoadErrorMessage;
    private string _selectedFriendToShareId = "";
    private bool _sharingBusy;
    private string? _sharingStatusMessage;
    private string? _sharingErrorMessage;

    // Circles
    private List<CircleModel> _circles = [];
    private string _selectedCircleId = "";
    private bool _circleBusy;

    private List<CircleModel> SharingCircles =>
        _circles.Where(circle => circle.Wishlists.Any(list => list.PublicId == WishlistId)).ToList();

    private IReadOnlyList<string> CircleNamesFor(ApplicationUserModel friend) =>
        CircleRules.GetSharingCircleNames(_circles, WishlistId, friend.Id);

    private string DetailsSectionHref => NavigationManager.GetUriWithQueryParameter("section", "details");

    private string SharingSummary => _wishlist switch
    {
        { IsPublicByLink: true } => UiText.Get("PublicWishlist.VisibilityHelp"),
        { IsPrivate: true } => UiText.Get("Web.OnlyYouCanSeeThisList2"),
        { IsFriendsOnly: true } => UiText.Get("Web.OnlyTheFriendsAndCirclesYouChooseCanSeeThisList"),
        _ => UiText.Get("Web.EveryoneInYourFriendListCanSeeThisList"),
    };

    private List<CircleModel> AvailableCircles =>
        _circles.Where(circle => circle.Wishlists.All(list => list.PublicId != WishlistId)).ToList();

    protected override Task OnInitializedAsync() => LoadWishlistAsync();

    private async Task LoadWishlistAsync()
    {
        _loadingWishlist = true;
        _loadErrorMessage = null;

        try
        {
            _currentUserId = await UserContextService.GetUserIdAsync();
            _wishlist = await WishlistService.GetWishlistByPublicIdAsync(WishlistId, _currentUserId);
            await SetupSecurity();

            if (_isOwner)
            {
                await Task.WhenAll(RefreshEventsAsync(), RefreshFriendsWithAccessAsync(), RefreshCirclesAsync(), RefreshPublicLinkAsync());
            }
        }
        catch (UnauthorizedAccessException)
        {
            NavigationManager.NavigateTo("/wishlists", replace: true);
        }
        catch (KeyNotFoundException)
        {
            NavigationManager.NavigateTo("/wishlists", replace: true);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load wishlist management for {WishlistId}", WishlistId);
            _loadErrorMessage = UiText.Get("Web.WeCouldntLoadThisWishlistsSettingsTryAgain");
        }
        finally
        {
            _loadingWishlist = false;
        }
    }

    private Task SetupSecurity()
    {
        if (_wishlist == null || string.IsNullOrEmpty(_currentUserId))
        {
            return Task.CompletedTask;
        }

        _isOwner = _wishlist.OwnerId == _currentUserId;
        return Task.CompletedTask;
    }

    private async Task HandleSubmit(WishlistModel updatedWishlist)
    {
        if (_savingDetails)
        {
            return;
        }

        _detailsStatusMessage = null;
        _detailsErrorMessage = null;

        if (string.IsNullOrWhiteSpace(_currentUserId))
        {
            _detailsErrorMessage = UiText.Get("Web.SignInAgainToUpdateThisWishlist");
            return;
        }

        _savingDetails = true;

        await Task.Yield();

        try
        {
            updatedWishlist.Name = updatedWishlist.Name.Trim();
            await WishlistService.UpdateWishlistByPublicIdAsync(WishlistId, updatedWishlist, _currentUserId);
            // Refresh to show updated visibility
            _wishlist = await WishlistService.GetWishlistByPublicIdAsync(WishlistId, _currentUserId);
            _sharingStatusMessage = null;
            _sharingErrorMessage = null;
            _detailsStatusMessage = UiText.Get("Web.ChangesSaved");
            await Task.WhenAll(RefreshFriendsWithAccessAsync(), RefreshPublicLinkAsync());
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to save wishlist details for {WishlistId}", WishlistId);
            _detailsErrorMessage = UiText.Get("Web.WeCouldntSaveYourChangesCheckYourConnectionAndTryAgain");
        }
        finally
        {
            _savingDetails = false;
        }
    }

    private Task ShowDeleteDialog()
    {
        _deleteErrorMessage = null;
        // ShowAsync renders the title and message before the dialog opens.
        return _deleteDialog.ShowAsync(
            UiText.Get("Web.DeleteWishlist"),
            UiText.Get("Web.DeleteSharedWishlistPrompt", _wishlist?.Name),
            "manage-wishlist-delete"
        );
    }

    private async Task HandleDeleteWishlist()
    {
        if (_isDeleting)
        {
            return;
        }

        _isDeleting = true;
        _deleteErrorMessage = null;

        try
        {
            await WishlistService.DeleteWishlistByPublicIdAsync(WishlistId, _currentUserId!);
            NavigationManager.NavigateTo("/wishlists");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error deleting wishlist {WishlistId}", WishlistId);
            _deleteErrorMessage = UiText.Get("Web.WeCouldntDeleteThisWishlistCheckYourConnectionAndTryAgain");
        }
        finally
        {
            _isDeleting = false;
        }
    }
}