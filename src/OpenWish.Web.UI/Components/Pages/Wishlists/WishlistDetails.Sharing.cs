using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using OpenWish.Shared.Extensions;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;

namespace OpenWish.Web.UI.Components.Pages.Wishlists;

public partial class WishlistDetails
{
    private async Task SetupSecurity()
    {
        if (_wishlist == null || string.IsNullOrEmpty(_currentUserId))
        {
            return;
        }

        _isOwner = _wishlist.OwnerId == _currentUserId;
        if (_isOwner)
        {
            _canEdit = true;
            return;
        }

        try
        {
            // Match the server's rules: Edit or Admin sharing, or an accepted member of a collaborative event list.
            _canEdit = await WishlistService.CanUserEditWishlistByPublicIdAsync(WishlistId, _currentUserId);
        }
        catch (HttpRequestException ex)
        {
            Logger.LogWarning(ex, "Could not check edit access for wishlist {WishlistId}", WishlistId);
            _canEdit = false;
        }
    }

    private bool CanSharePublicLink => _isOwner && _wishlist is { IsPublicByLink: true, IsArchived: false };

    private async Task<string> GetShareableUrlAsync()
    {
        if (CanSharePublicLink)
        {
            var link = await WishlistService.GetPublicLinkAsync(WishlistId, _currentUserId!);
            return NavigationManager.ToAbsoluteUri(link.Path).AbsoluteUri;
        }

        return ShareableUrl.FromCurrentUri(NavigationManager.Uri);
    }

    private async Task ShareWishlist()
    {
        try
        {
            var wishlistUrl = await GetShareableUrlAsync();
            await JSRuntime.InvokeVoidAsync("navigator.clipboard.writeText", wishlistUrl);
            FeedbackMessage = UiText.Get("Web.WishlistURLCopiedToClipboard");
            _feedbackIsError = false;
            _linkCopied = true;

            _ = ResetLinkCopiedAsync();
            return;
        }
        catch
        {
            FeedbackMessage = UiText.Get("Web.UnableToCopyPleaseCopyTheURLManually");
            _feedbackIsError = true;
        }

    }

    private async Task CopyWishlistText()
    {
        if (_wishlist is null)
        {
            return;
        }

        try
        {
            var url = await GetShareableUrlAsync();
            var items = CanSharePublicLink
                ? _items.Where(item => !item.IsPrivate && !item.Deleted)
                : _items;
            var text = WishlistText.Build(_wishlist.Name, items, url);
            await JSRuntime.InvokeVoidAsync("openWishCopyText", text);
            FeedbackMessage = UiText.Get("Web.WishlistCopiedAsText");
            _feedbackIsError = false;
            _textCopied = true;

            _ = ResetTextCopiedAsync();
            return;
        }
        catch
        {
            FeedbackMessage = UiText.Get("Web.UnableToCopyPleaseTryAgainOrUsePrint");
            _feedbackIsError = true;
        }

    }

    private async Task ResetTextCopiedAsync()
    {
        await Task.Delay(_feedbackDisplayDuration / 2);
        if (_isDisposed)
        {
            return;
        }

        _textCopied = false;
        await InvokeAsync(StateHasChanged);
    }

    private async Task DownloadWishlistCsv()
    {
        if (_wishlist is null)
        {
            return;
        }

        try
        {
            await JSRuntime.InvokeVoidAsync(
                "openWishDownloadText", $"{CsvFile.FileName(_wishlist.Name, "wishlist")}.csv", WishlistCsv.Build(_items), "text/csv");
            FeedbackMessage = UiText.Get("Web.WishlistDownloadedAsASpreadsheet");
            _feedbackIsError = false;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not download wishlist {WishlistId} as CSV", WishlistId);
            FeedbackMessage = UiText.Get("Web.UnableToDownloadTheListPleaseTryAgain");
            _feedbackIsError = true;
        }


    }

    private async Task PrintWishlist()
    {
        try
        {
            await JSRuntime.InvokeVoidAsync("window.print");
        }
        catch (JSException ex)
        {
            Logger.LogWarning(ex, "Could not open the print dialog for wishlist {WishlistId}", WishlistId);
            FeedbackMessage = UiText.Get("Web.UnableToOpenPrintingOnThisDevice");
            _feedbackIsError = true;

        }
    }

    private async Task ResetLinkCopiedAsync()
    {
        await Task.Delay(_feedbackDisplayDuration / 2);
        if (_isDisposed)
        {
            return;
        }

        _linkCopied = false;
        await InvokeAsync(StateHasChanged);
    }
}