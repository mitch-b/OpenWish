using Microsoft.AspNetCore.Components;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;

namespace OpenWish.Web.UI.Components.Pages.Wishlists;

public partial class WishlistDetails
{
    private bool CanMoveItem(WishlistItemModel item, int direction)
    {
        if (!CanReorder)
        {
            return false;
        }

        var matchingItems = _filteredItems
            .Where(candidate => candidate.IsPinned == item.IsPinned)
            .ToList();
        var itemIndex = matchingItems.FindIndex(candidate => candidate.PublicId == item.PublicId);
        return itemIndex + direction >= 0 && itemIndex + direction < matchingItems.Count;
    }

    private async Task MoveItemAsync(WishlistItemModel item, int direction)
    {
        if (!CanMoveItem(item, direction))
        {
            return;
        }

        var orderedItems = _items
            .OrderByDescending(candidate => candidate.IsPinned)
            .ThenBy(candidate => candidate.OrderIndex)
            .ToList();
        var matchingIndexes = orderedItems
            .Select((candidate, index) => new { candidate, index })
            .Where(entry => entry.candidate.IsPinned == item.IsPinned)
            .Select(entry => entry.index)
            .ToList();
        var currentIndex = orderedItems.FindIndex(candidate => candidate.PublicId == item.PublicId);
        var matchingIndex = matchingIndexes.IndexOf(currentIndex);
        var targetIndex = matchingIndexes[matchingIndex + direction];

        (orderedItems[currentIndex], orderedItems[targetIndex]) = (orderedItems[targetIndex], orderedItems[currentIndex]);

        _isRanking = true;
        try
        {
            var savedItems = await WishlistItemService.ReorderWishlistItemsByPublicIdAsync(
                WishlistId,
                new() { OrderedItemPublicIds = orderedItems.Select(candidate => candidate.PublicId).ToList() },
                _currentUserId!);
            _items = savedItems.Where(ShouldDisplayItem).ToList();
            ApplyFiltersAndSort();
            FeedbackMessage = UiText.Get(direction < 0 ? "Wishlist.MovedUp" : "Wishlist.MovedDown", item.Name);
            _feedbackIsError = false;
        }
        catch (HttpRequestException)
        {
            await RefreshItemsAfterRankingFailureAsync(UiText.Get("Web.TheOrderCouldNotBeSavedRefreshYourIdeasAndTryAgain"));
        }
        catch (ArgumentException)
        {
            await RefreshItemsAfterRankingFailureAsync(UiText.Get("Web.YourIdeasChangedBeforeThisMoveWasSavedTheyHaveBeenRefreshed"));
        }
        catch (KeyNotFoundException)
        {
            await RefreshItemsAfterRankingFailureAsync(UiText.Get("Web.ThatIdeaIsNoLongerAvailableYourIdeasHaveBeenRefreshed"));
        }
        finally
        {
            _isRanking = false;
        }
    }

    private IReadOnlyList<WishlistItemModel> StaleItems =>
        _items is null ? [] : WishlistFreshness.GetStaleItems(_items, DateTimeOffset.UtcNow);

    private string? _confirmingItemId;
    private WishlistItemModel? _receivedTarget;
    private string _thankYouMessage = string.Empty;
    private bool _isSavingReceived;
    private string? _restoringItemId;

    private bool CanMarkReceived =>
        _isOwner && (_wishlist?.Event is not { } occasion || occasion.Date <= DateTimeOffset.UtcNow);

    private ElementReference _thankYouField;
    private ElementReference _appliedFiltersHeading;
    private bool _focusAppliedFilters;
    private bool _focusThankYouField;

    private void BeginMarkReceived(WishlistItemModel item)
    {
        _receivedTarget = item;
        _focusThankYouField = true;
        _thankYouMessage = string.Empty;
    }

    private async Task ConfirmMarkReceivedAsync()
    {
        if (_receivedTarget is null || _isSavingReceived || string.IsNullOrWhiteSpace(_currentUserId))
        {
            return;
        }

        var target = _receivedTarget;
        _isSavingReceived = true;
        try
        {
            await WishlistItemService.SetWishlistItemReceivedByPublicIdAsync(
                WishlistId,
                target.PublicId,
                new SetWishlistItemReceivedRequest { IsReceived = true, ThankYouMessage = _thankYouMessage },
                _currentUserId);
            _receivedTarget = null;
            await ReloadAfterReceivedChangeAsync(UiText.Get("Web.MovedToReceived", target.Name));
        }
        catch (Exception ex) when (ex is HttpRequestException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
        {
            FeedbackMessage = ex is HttpRequestException or ArgumentException
                ? ex.Message
                : UiText.Get("Web.WeCouldntMarkAsReceivedRefreshThePageAndTryAgain", target.Name);
            _feedbackIsError = true;
        }
        finally
        {
            _isSavingReceived = false;
        }
    }

    private async Task MoveBackToWishlistAsync(WishlistItemModel item)
    {
        if (_restoringItemId is not null || string.IsNullOrWhiteSpace(_currentUserId))
        {
            return;
        }

        _restoringItemId = item.PublicId;
        try
        {
            await WishlistItemService.SetWishlistItemReceivedByPublicIdAsync(
                WishlistId,
                item.PublicId,
                new SetWishlistItemReceivedRequest { IsReceived = false },
                _currentUserId);
            await ReloadAfterReceivedChangeAsync(UiText.Get("Web.IsBackOnYourWishlist", item.Name));
        }
        catch (Exception ex) when (ex is HttpRequestException or KeyNotFoundException or UnauthorizedAccessException)
        {
            FeedbackMessage = UiText.Get("Web.WeCouldntMoveBackRefreshThePageAndTryAgain", item.Name);
            _feedbackIsError = true;
        }
        finally
        {
            _restoringItemId = null;
        }
    }

    private async Task ArchiveItemAsync(WishlistItemModel item)
    {
        if (_confirmingItemId is not null || string.IsNullOrWhiteSpace(_currentUserId))
        {
            return;
        }

        _confirmingItemId = item.PublicId;
        try
        {
            await WishlistItemService.SetWishlistItemArchivedByPublicIdAsync(WishlistId, item.PublicId, true, _currentUserId);
            await ReloadAfterReceivedChangeAsync(UiText.Get("Web.WasArchivedRestoreItAnyTimeFromArchived", item.Name));
        }
        catch (Exception ex) when (ex is HttpRequestException or KeyNotFoundException or UnauthorizedAccessException)
        {
            FeedbackMessage = UiText.Get("Web.WeCouldntArchiveRefreshThePageAndTryAgain", item.Name);
            _feedbackIsError = true;
        }
        finally
        {
            _confirmingItemId = null;
        }
    }

    private async Task RestoreArchivedAsync(WishlistItemModel item)
    {
        if (_restoringItemId is not null || string.IsNullOrWhiteSpace(_currentUserId))
        {
            return;
        }

        _restoringItemId = item.PublicId;
        try
        {
            await WishlistItemService.SetWishlistItemArchivedByPublicIdAsync(WishlistId, item.PublicId, false, _currentUserId);
            await ReloadAfterReceivedChangeAsync(UiText.Get("Web.IsBackOnYourWishlist", item.Name));
        }
        catch (Exception ex) when (ex is HttpRequestException or KeyNotFoundException or UnauthorizedAccessException)
        {
            FeedbackMessage = UiText.Get("Web.WeCouldntRestoreRefreshThePageAndTryAgain", item.Name);
            _feedbackIsError = true;
        }
        finally
        {
            _restoringItemId = null;
        }
    }

    private async Task ReloadAfterReceivedChangeAsync(string message)
    {
        _wishlist = await WishlistService.GetWishlistByPublicIdAsync(WishlistId, _currentUserId);
        await LoadItems();
        FeedbackMessage = message;
        _feedbackIsError = false;
    }

    private async Task ConfirmStillWantedAsync(WishlistItemModel item)
    {
        if (_confirmingItemId is not null || string.IsNullOrWhiteSpace(_currentUserId))
        {
            return;
        }

        _confirmingItemId = item.PublicId;
        try
        {
            var savedItem = await WishlistItemService.ConfirmWishlistItemStillWantedByPublicIdAsync(WishlistId, item.PublicId, _currentUserId);
            var itemIndex = _items.FindIndex(candidate => candidate.PublicId == item.PublicId);
            if (itemIndex >= 0)
            {
                savedItem.Comments = _items[itemIndex].Comments;
                savedItem.Reservations = _items[itemIndex].Reservations;
                _items[itemIndex] = savedItem;
            }

            ApplyFiltersAndSort();
            FeedbackMessage = UiText.Get("Web.KeptOnYourList", savedItem.Name);
            _feedbackIsError = false;
        }
        catch (Exception ex) when (ex is HttpRequestException or KeyNotFoundException or UnauthorizedAccessException)
        {
            FeedbackMessage = UiText.Get("Web.WeCouldntConfirmRefreshThePageAndTryAgain", item.Name);
            _feedbackIsError = true;
        }
        finally
        {
            _confirmingItemId = null;
        }
    }

    private async Task HandleOrganizeChangedAsync(string message)
    {
        try
        {
            await LoadItems();
        }
        catch (Exception ex) when (ex is HttpRequestException or KeyNotFoundException or UnauthorizedAccessException)
        {
            FeedbackMessage = string.IsNullOrEmpty(message)
                ? UiText.Get("Web.WeCouldntRefreshYourIdeasReloadThePageToSeeTheirCurrent")
                : UiText.Get("Web.WeCouldntRefreshTheListSoReloadThePageToSeeThe", message);
            _feedbackIsError = string.IsNullOrEmpty(message);
            return;
        }

        if (string.IsNullOrEmpty(message))
        {
            FeedbackMessage = UiText.Get("Web.YourIdeasChangedBeforeThatWasSavedTheyHaveBeenRefreshed");
            _feedbackIsError = true;
        }
        else
        {
            FeedbackMessage = message;
            _feedbackIsError = false;
        }
    }

    private async Task ToggleItemPinAsync(WishlistItemModel item)
    {
        if (_isRanking)
        {
            return;
        }

        _isRanking = true;
        try
        {
            var savedItem = await WishlistItemService.UpdateWishlistItemPinByPublicIdAsync(
                WishlistId,
                item.PublicId,
                !item.IsPinned,
                _currentUserId!);
            var itemIndex = _items.FindIndex(candidate => candidate.PublicId == item.PublicId);
            if (itemIndex >= 0)
            {
                savedItem.Comments = _items[itemIndex].Comments;
                savedItem.Reservations = _items[itemIndex].Reservations;
                _items[itemIndex] = savedItem;
            }

            ApplyFiltersAndSort();
            FeedbackMessage = savedItem.IsPinned
                ? UiText.Get("Web.MarkedAsMostWanted", savedItem.Name)
                : UiText.Get("Web.RemovedFromMostWanted", savedItem.Name);
            _feedbackIsError = false;
        }
        catch (HttpRequestException)
        {
            await RefreshItemsAfterRankingFailureAsync(UiText.Get("Web.TheMostWantedStatusCouldNotBeSavedRefreshYourIdeasAnd"));
        }
        catch (ArgumentException)
        {
            await RefreshItemsAfterRankingFailureAsync(UiText.Get("Web.YourIdeasChangedBeforeThisUpdateWasSavedTheyHaveBeenRefreshed"));
        }
        catch (KeyNotFoundException)
        {
            await RefreshItemsAfterRankingFailureAsync(UiText.Get("Web.ThatIdeaIsNoLongerAvailableYourIdeasHaveBeenRefreshed"));
        }
        finally
        {
            _isRanking = false;
        }
    }

    private async Task RefreshItemsAfterRankingFailureAsync(string message)
    {
        try
        {
            FeedbackMessage = message;
            await LoadItems();
        }
        catch (HttpRequestException)
        {
            FeedbackMessage = UiText.Get("Web.TheIdeasCouldNotBeRefreshedTryAgain");
        }
        catch (KeyNotFoundException)
        {
            FeedbackMessage = UiText.Get("Web.ThisWishlistIsNoLongerAvailable");
        }

        _feedbackIsError = true;
    }
}