using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;

namespace OpenWish.Web.UI.Components.Pages.Wishlists;

public partial class ManageWishlist
{
    private async Task RefreshPublicLinkAsync(bool replace = false)
    {
        _publicLinkFeedback = null;
        _confirmReplaceLink = false;
        if (_wishlist is not { IsPublicByLink: true, IsArchived: false } || _currentUserId is null)
        {
            _publicLink = null;
            return;
        }

        _publicLinkBusy = true;
        try
        {
            var link = await WishlistService.GetPublicLinkAsync(WishlistId, _currentUserId, replace);
            _publicLink = NavigationManager.ToAbsoluteUri(link.Path).AbsoluteUri;
            if (replace)
            {
                _publicLinkFeedback = UiText.Get("PublicWishlist.LinkReplaced");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or KeyNotFoundException or UnauthorizedAccessException)
        {
            _publicLink = null;
            _publicLinkFeedback = UiText.Get("PublicWishlist.CouldNotLoadLink");
        }
        finally
        {
            _publicLinkBusy = false;
        }
    }

    private async Task CopyPublicLinkAsync()
    {
        if (_publicLink is null)
        {
            return;
        }

        try
        {
            // app.js copies inside the native click so Safari allows it; read that result here.
            _publicLinkFeedback = await JSRuntime.InvokeAsync<bool>("openWishLastCopyResult")
                ? UiText.Get("Web.LinkCopied")
                : UiText.Get("PublicWishlist.CopyManually");
        }
        catch (JSException)
        {
            _publicLinkFeedback = UiText.Get("PublicWishlist.CopyManually");
        }
    }

    private async Task RefreshCirclesAsync()
    {
        try
        {
            _circles = (await CircleService.GetCirclesAsync(_currentUserId!)).ToList();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load circles for wishlist {WishlistId}", WishlistId);
            _circles = [];
        }
    }

    private Task ShareWithCircleAsync() =>
        ChangeCircleSharingAsync(
            _selectedCircleId,
            circle => CircleService.ShareWishlistAsync(_currentUserId!, circle, WishlistId),
            circle => UiText.Get("Web.SharedWithFriendsWhoJoinItLaterWillSeeThisListToo", circle.Name));

    private Task UnshareWithCircleAsync(CircleModel circle) =>
        ChangeCircleSharingAsync(
            circle.PublicId,
            id => CircleService.UnshareWishlistAsync(_currentUserId!, id, WishlistId),
            updated => UiText.Get("Web.StoppedSharingWith", updated.Name));

    private async Task ChangeCircleSharingAsync(string circlePublicId, Func<string, Task<CircleModel>> action, Func<CircleModel, string> message)
    {
        if (_circleBusy || string.IsNullOrEmpty(circlePublicId))
        {
            return;
        }

        _circleBusy = true;
        _sharingStatusMessage = null;
        _sharingErrorMessage = null;
        try
        {
            var updated = await action(circlePublicId);
            _selectedCircleId = "";
            await RefreshCirclesAsync();
            await RefreshFriendsWithAccessAsync();
            _sharingStatusMessage = message(updated);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            _sharingErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to change circle sharing for wishlist {WishlistId}", WishlistId);
            _sharingErrorMessage = UiText.Get("Web.WeCouldntChangeSharingForThatCircleTryAgain");
        }
        finally
        {
            _circleBusy = false;
        }
    }

    private async Task RefreshFriendsWithAccessAsync()
    {
        if (string.IsNullOrEmpty(_currentUserId) || _wishlist == null)
        {
            _friendsWithAccess.Clear();
            _loadingFriendsWithAccess = false;
            return;
        }

        try
        {
            _loadingFriendsWithAccess = true;
            _friendsLoadErrorMessage = null;

            _friendsWithAccess = (await WishlistSharingService.GetFriendsWithAccessByPublicIdAsync(WishlistId, _currentUserId!)).ToList();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load friends with access for wishlist {WishlistId}", WishlistId);
            _friendsWithAccess.Clear();
            _allFriends.Clear();
            _availableFriendsToShare.Clear();
            _availableFriendsLoadErrorMessage = null;
            _friendsLoadErrorMessage = UiText.Get("Web.WeCouldntLoadWhoCanSeeThisWishlistTryAgain");
            return;
        }
        finally
        {
            _loadingFriendsWithAccess = false;
        }

        if (_wishlist.IsFriendsOnly)
        {
            await RefreshAvailableFriendsAsync();
        }
        else
        {
            _allFriends.Clear();
            _availableFriendsToShare.Clear();
            _availableFriendsLoadErrorMessage = null;
        }
    }

    private async Task RefreshAvailableFriendsAsync()
    {
        if (string.IsNullOrEmpty(_currentUserId))
        {
            return;
        }

        try
        {
            _loadingAvailableFriends = true;
            _availableFriendsLoadErrorMessage = null;
            _allFriends = (await FriendService.GetFriendsAsync(_currentUserId)).ToList();

            var friendsWithAccessIds = _friendsWithAccess.Select(friend => friend.Id).ToHashSet();
            _availableFriendsToShare = _allFriends
                .Where(friend => !friendsWithAccessIds.Contains(friend.Id))
                .ToList();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load available friends for wishlist {WishlistId}", WishlistId);
            _allFriends.Clear();
            _availableFriendsToShare.Clear();
            _availableFriendsLoadErrorMessage = UiText.Get("Web.WeCouldntLoadFriendsToShareWithTryAgain");
        }
        finally
        {
            _loadingAvailableFriends = false;
        }
    }

    private async Task AddFriendAccess()
    {
        if (string.IsNullOrEmpty(_selectedFriendToShareId) || _wishlist == null || _sharingBusy)
        {
            return;
        }

        try
        {
            _sharingBusy = true;
            _sharingErrorMessage = null;
            _sharingStatusMessage = null;

            await WishlistSharingService.ShareWishlistByPublicIdAsync(WishlistId, _selectedFriendToShareId, "View", _currentUserId!);

            var friendName = _allFriends.FirstOrDefault(f => f.Id == _selectedFriendToShareId)?.UserName ?? "Friend";
            _sharingStatusMessage = UiText.Get("Web.AccessGrantedTo", friendName);
            _selectedFriendToShareId = "";

            await RefreshFriendsWithAccessAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to add friend access for wishlist {WishlistId}", WishlistId);
            _sharingErrorMessage = UiText.Get("Web.FailedToGrantAccessPleaseTryAgain");
        }
        finally
        {
            _sharingBusy = false;

        }
    }

    private async Task RemoveFriendAccess(string friendId)
    {
        if (string.IsNullOrEmpty(friendId) || _wishlist == null || _sharingBusy)
        {
            return;
        }

        try
        {
            _sharingBusy = true;
            _sharingErrorMessage = null;
            _sharingStatusMessage = null;

            var removed = await WishlistSharingService.RemoveWishlistPermissionByPublicIdAsync(WishlistId, friendId, _currentUserId!);

            var friendName = _friendsWithAccess.FirstOrDefault(f => f.Id == friendId)?.UserName ?? "Friend";
            await RefreshFriendsWithAccessAsync();

            if (_friendsLoadErrorMessage is not null)
            {
                return;
            }

            // Judge what is left from the refreshed access list, not circle membership alone.
            var stillSees = _friendsWithAccess.FirstOrDefault(f => f.Id == friendId);
            var viaCircles = stillSees is null ? [] : CircleNamesFor(stillSees);
            if (stillSees is null)
            {
                if (removed)
                {
                    _sharingStatusMessage = UiText.Get("Web.AccessRemovedFor", friendName);
                }
                else
                {
                    _sharingErrorMessage = UiText.Get("Web.NoLongerHasDirectAccessToThisList", friendName);
                }
            }
            else if (viaCircles.Count > 0)
            {
                var circleNames = CircleRules.JoinNames(viaCircles);
                if (removed)
                {
                    _sharingStatusMessage = UiText.Get("Web.DirectAccessRemovedForWhoStillSeesThisListThrough", friendName, circleNames);
                }
                else
                {
                    _sharingErrorMessage = UiText.Get("Web.SeesThisListThroughStopSharingWithTheCircleOrRemoveFrom", friendName, circleNames, friendName);
                }
            }
            else
            {
                _sharingErrorMessage = UiText.Get("Web.StillHasAccessToThisListTryAgain", friendName);
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to remove friend access for wishlist {WishlistId}", WishlistId);
            _sharingErrorMessage = UiText.Get("Web.FailedToRemoveAccessPleaseTryAgain");
        }
        finally
        {
            _sharingBusy = false;
            StateHasChanged();
        }
    }
}