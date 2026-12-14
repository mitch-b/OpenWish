using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Shared.Products;

namespace OpenWish.Web.UI.Components.Pages.Wishlists;

public partial class WishlistDetails
{
    private void ShowAddItemModal()
    {
        _modalItem = new WishlistItemModel();
        _itemModal?.Show(_modalItem);
    }

    /// <summary>
    /// Called from app.js when someone pastes a product link outside a text field on this page.
    /// </summary>
    [JSInvokable]
    public Task ImportPastedProductLink(string text)
    {
        if (!_canEdit || _itemModal is null || _itemModal.IsVisible || !ProductLink.ContainsWebAddress(text))
        {
            return Task.CompletedTask;
        }

        return InvokeAsync(() =>
        {
            _modalItem = new WishlistItemModel();
            _itemModal.Show(_modalItem, text);
        });
    }

    private void HandleItemEditClick(WishlistItemModel item)
    {
        _modalItem = new WishlistItemModel
        {
            PublicId = item.PublicId,
            Name = item.Name,
            Description = item.Description,
            Price = item.Price,
            PriceCurrency = item.PriceCurrency,
            Url = item.Url,
            WhereToBuy = item.WhereToBuy,
            Priority = item.Priority,
            IsPrivate = item.IsPrivate,
            Image = item.Image,
            SourceAppName = item.SourceAppName
        };
        _itemModal?.Show(_modalItem);
    }

    private async Task HandleModalSubmit(WishlistItemModel item)
    {
        WishlistItemModel savedItem;
        var existingItemIndex = _items.FindIndex(existingItem => existingItem.PublicId == item.PublicId);
        var isEditing = existingItemIndex >= 0;

        if (isEditing)
        {
            if (string.IsNullOrWhiteSpace(_currentUserId))
            {
                return;
            }

            savedItem = await WishlistItemService.UpdateWishlistItemByPublicIdAsync(WishlistId, item.PublicId, item, _currentUserId);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(_currentUserId))
            {
                return;
            }

            savedItem = await WishlistItemService.AddItemToWishlistByPublicIdAsync(WishlistId, item, _currentUserId);
        }

        if (existingItemIndex >= 0)
        {
            if (ShouldDisplayItem(savedItem))
            {
                var existingItem = _items[existingItemIndex];
                savedItem.Comments = existingItem.Comments;
                savedItem.Reservations = existingItem.Reservations;
                _items[existingItemIndex] = savedItem;
            }
            else
            {
                _items.RemoveAt(existingItemIndex);
            }
        }
        else if (ShouldDisplayItem(savedItem))
        {
            _items.Add(savedItem);
        }

        RefreshPriceCurrencies();
        ApplyFiltersAndSort();
        FeedbackMessage = isEditing
            ? UiText.Get("Web.ChangesToSaved", savedItem.Name)
            : UiText.Get("Web.AddedToTheWishlist", savedItem.Name);
        _feedbackIsError = false;

        var isHiddenByFilters = HasActiveFilters
            && ShouldDisplayItem(savedItem)
            && !_filteredItems.Any(candidate => candidate.PublicId == savedItem.PublicId);
        if (isHiddenByFilters)
        {
            FeedbackMessage += UiText.Get("Web.ItIsntShownBecauseOfYourCurrentFilters");
        }

        _hiddenItemFeedback = isHiddenByFilters ? FeedbackMessage : null;
    }

    private void ShowAllAfterHiddenItem()
    {
        ClearAllFilters();
        DismissFeedback();
    }

    private void HandleModalCancel()
    {
        _modalItem = new WishlistItemModel();
    }

    private async Task ShowItemDeleteDialogAsync(WishlistItemModel item)
    {
        if (_isDeletingItem)
        {
            return;
        }

        _itemPendingDeletion = item;
        _deleteItemError = null;
        var itemName = GetItemName(item);
        await _deleteDialog.ShowAsync(
            UiText.Get("Web.DeleteItem"),
            UiText.Get("Web.DeleteCoordinatedIdeaPrompt", itemName),
            $"delete-wishlist-item-{item.PublicId}");
    }

    private async Task ConfirmItemDeleteAsync()
    {
        if (_isDeletingItem || _itemPendingDeletion is null)
        {
            return;
        }

        var item = _itemPendingDeletion;
        var itemName = GetItemName(item);
        _isDeletingItem = true;
        _deleteItemError = null;
        try
        {
            var deleted = await WishlistItemService.RemoveItemFromWishlistByPublicIdAsync(WishlistId, item.PublicId, _currentUserId ?? string.Empty);
            if (!deleted)
            {
                throw new InvalidOperationException("The delete request was not completed.");
            }

            await RemoveDeletedItemAsync(item, UiText.Get("Wishlist.ItemDeleted", itemName), isError: false);
        }
        catch (KeyNotFoundException)
        {
            // The owner hid or removed the item after this page loaded.
            await RemoveDeletedItemAsync(item, UiText.Get("Wishlist.ItemNoLongerAvailable", itemName), isError: true);
        }
        catch (UnauthorizedAccessException)
        {
            _canEdit = false;
            _deleteItemError = UiText.Get("Web.CouldNotBeDeletedBecauseYouCanNoLongerEditThisWishlist", itemName);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _deleteItemError = UiText.Get("Web.CouldNotBeDeletedCheckYourConnectionAndTryAgain", itemName);
        }
        finally
        {
            _isDeletingItem = false;
        }
    }

    private async Task RemoveDeletedItemAsync(WishlistItemModel item, string message, bool isError)
    {
        _items.RemoveAll(existingItem => existingItem.PublicId == item.PublicId);
        if (_expandedItemId == item.PublicId)
        {
            _expandedItemId = null;
        }
        RefreshPriceCurrencies();
        ApplyFiltersAndSort();
        FeedbackMessage = message;
        _feedbackIsError = isError;
        _itemPendingDeletion = null;
        await _deleteDialog.Close();
    }

    private static string GetItemName(WishlistItemModel item) =>
        string.IsNullOrWhiteSpace(item.Name) ? UiText.Get("Web.ThisItem") : item.Name;
}