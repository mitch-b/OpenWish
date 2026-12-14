using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Web.UI.Components.Wishlist;

namespace OpenWish.Web.UI.Components.Pages.Wishlists;

public partial class WishlistDetails
{
    [Parameter]
    public string WishlistId { get; set; } = string.Empty;

    [SupplyParameterFromQuery(Name = "budget")]
    public string? BudgetQuery { get; set; }

    [SupplyParameterFromQuery(Name = "budgetCurrency")]
    public string? BudgetCurrencyQuery { get; set; }

    // The public ID of an idea that was just added on the add page; the name comes from the list, never the link.
    [SupplyParameterFromQuery(Name = "added")]
    public string? AddedItemId { get; set; }

    private WishlistModel? _wishlist;
    private List<WishlistItemModel> _items = new();
    private List<WishlistItemModel> _filteredItems = new();
    private WishlistItemModel _modalItem = new();
    private WishlistItemModal? _itemModal;
    private WishlistDeleteDialog _deleteDialog = default!;
    private string? _currentUserId;
    private bool _canEdit;
    private bool _isOwner;
    private string FilteredItemCountMessage =>
        UiText.Plural("Wishlist.FilteredItemCount", _items.Count, _filteredItems.Count, _items.Count);
    private string SortBy { get; set; } = "custom";
    private bool SortAscending { get; set; } = true;
    private string ViewMode { get; set; } = "list"; // "grid" or "list"
    private string SearchQuery { get; set; } = "";
    private bool _showFilters = false;
    private readonly HashSet<string> _priorityFilters = new();
    private readonly HashSet<string> _statusFilters = new();
    private decimal MinPrice { get; set; } = 0;
    private decimal MaxPrice { get; set; } = 10000;
    private decimal PriceCeiling => Math.Max(10000, GetMaxPrice());
    private IReadOnlyList<string> PriceCurrencies { get; set; } = [];
    private string? _selectedPriceRangeCurrency;
    private string PriceRangeCurrencySelection
    {
        get => _selectedPriceRangeCurrency ?? CurrencyOptions.DefaultCurrency;
        set => _selectedPriceRangeCurrency = value;
    }
    private bool BudgetFilterActive { get; set; }
    private string? BudgetCurrency => BudgetCurrencyQuery is null ? Currencies.Legacy : Currencies.Normalize(BudgetCurrencyQuery);
    private decimal? ValidBudget => BudgetCurrency is { } currency && GiftBudget.Parse(BudgetQuery) is { } budget &&
        Currencies.Round(budget, currency) == budget ? budget : null;
    private bool HasBudget => ValidBudget.HasValue;
    private string BudgetDisplay => UiText.Money(ValidBudget, BudgetCurrency) ?? string.Empty;
    private int PricedItemCount => _items.Count(CanComparePrice);
    private int WithinBudgetItemCount => HasBudget
        ? _items.Count(item => CanComparePrice(item) && item.Price <= ValidBudget)
        : 0;
    private string? _expandedItemId;
    private WishlistItemList? _itemListRef;
    private string? _pendingInteractionItemId;
    private string? _gridCoordinationItemId;
    private static readonly TimeSpan _feedbackDisplayDuration = TimeSpan.FromSeconds(8);
    private string _feedbackText = string.Empty;
    private int _feedbackGeneration;
    private int _scheduledGeneration;
    private string FeedbackMessage
    {
        get => _feedbackText;
        set
        {
            _feedbackText = value;
            _feedbackGeneration++;
        }
    }
    private string? _hiddenItemFeedback;
    private bool _isDisposed;
    private bool _linkCopied;
    private bool _textCopied;
    private bool _feedbackIsError;
    private WishlistItemModel? _itemPendingDeletion;
    private bool _isDeletingItem;
    private bool _isRanking;
    private string? _deleteItemError;
    private (string? Amount, string? Currency) _appliedBudgetQuery;
    private readonly string _pasteListenerKey = $"wishlist-details-{Guid.NewGuid():N}";
    private DotNetObjectReference<WishlistDetails>? _pasteListenerReference;
    private bool _isListeningForPaste;
    private bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(SearchQuery) ||
        _priorityFilters.Count > 0 ||
        _statusFilters.Count > 0 ||
        MinPrice > 0 ||
        MaxPrice < PriceCeiling ||
        BudgetFilterActive;
    private string? OwnerSubtitle =>
        _isOwner || _wishlist?.Owner is not { } owner
            ? null
            : PublicDisplayName.ForGiftRecipient(owner.UserName, null);

    private bool CanReorder => _isOwner && !_isRanking && SortBy == "custom" && !HasActiveFilters;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            _currentUserId = await UserContextService.GetUserIdAsync();
            _wishlist = await WishlistService.GetWishlistByPublicIdAsync(WishlistId, _currentUserId);
            await SetupSecurity();
            await LoadItems();
            AnnounceAddedItem();
        }
        catch (UnauthorizedAccessException)
        {
            // Redirect to access denied or navigate away
            NavigationManager.NavigateTo("/wishlists", replace: true);
        }
        catch (KeyNotFoundException)
        {
            // Wishlist not found, redirect to wishlists
            NavigationManager.NavigateTo("/wishlists", replace: true);
        }
    }

    protected override void OnParametersSet()
    {
        if (_appliedBudgetQuery == (BudgetQuery, BudgetCurrencyQuery))
        {
            return;
        }

        _appliedBudgetQuery = (BudgetQuery, BudgetCurrencyQuery);
        ApplyBudgetQuery();
    }

    private void AnnounceAddedItem()
    {
        if (string.IsNullOrWhiteSpace(AddedItemId))
        {
            return;
        }

        var added = _items.FirstOrDefault(item => item.PublicId == AddedItemId);
        if (added is not null)
        {
            FeedbackMessage = UiText.Get("Web.WasAddedToYourList", added.Name);
        }
    }

    private async Task LoadItems()
    {
        var requesterId = _currentUserId;
        if (string.IsNullOrEmpty(requesterId))
        {
            requesterId = await UserContextService.GetUserIdAsync();
        }

        var items = await WishlistItemService.GetWishlistItemsByPublicIdAsync(WishlistId, requesterId!);
        _items = items
            .Where(ShouldDisplayItem)
            .ToList();
        RefreshPriceCurrencies();
        MaxPrice = PriceCeiling;
        ApplyBudgetQuery();
    }

    // Item adds, edits, and deletions can introduce or remove a currency, so rebuild the price-range choices after each.
    private void RefreshPriceCurrencies()
    {
        PriceCurrencies = _items.Where(item => item.Price.HasValue)
            .Select(item => Currencies.Stored(item.PriceCurrency))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (_selectedPriceRangeCurrency is null || !PriceCurrencies.Contains(_selectedPriceRangeCurrency))
        {
            _selectedPriceRangeCurrency = PriceCurrencies.Contains(CurrencyOptions.DefaultCurrency)
                ? CurrencyOptions.DefaultCurrency
                : PriceCurrencies.FirstOrDefault();
            MinPrice = 0;
            MaxPrice = PriceCeiling;
        }
    }

    private void ApplyBudgetQuery()
    {
        BudgetFilterActive = HasBudget && PricedItemCount > 0;
        if (!HasBudget && SortBy == "budget")
        {
            SortBy = "custom";
            SortAscending = true;
        }

        ApplyFiltersAndSort();
    }

    private void SetViewMode(string mode)
    {
        ViewMode = mode;
        StateHasChanged();
    }

    private void ToggleItemDetails(string itemId)
    {
        _expandedItemId = _expandedItemId == itemId ? null : itemId;
    }

    private bool ShouldDisplayItem(WishlistItemModel item)
    {
        if (_isOwner)
        {
            return !item.IsHiddenFromOwner;
        }

        return !item.IsPrivate;
    }

    private async Task FocusCommentsAsync()
    {
        if (GetCommentCount() == 0)
        {
            await NotifyNoCommentsAsync();
            return;
        }

        if (!_filteredItems.Any(i => i.Comments.Any()))
        {
            SearchQuery = "";
            _priorityFilters.Clear();
            _statusFilters.Clear();
            _statusFilters.Add("commented");
            MinPrice = 0;
            MaxPrice = PriceCeiling;
            ApplyFiltersAndSort();
        }

        var targetItem = _filteredItems.FirstOrDefault(i => i.Comments.Any())
                         ?? _items.FirstOrDefault(i => i.Comments.Any());

        if (targetItem == null)
        {
            await NotifyNoCommentsAsync();
            return;
        }

        ViewMode = "list";
        _showFilters = false;
        _pendingInteractionItemId = targetItem.PublicId;

        await InvokeAsync(StateHasChanged);
    }

    private async Task NotifyNoCommentsAsync()
    {
        FeedbackMessage = UiText.Get("Web.NoCommentsToDisplayYet");
        _feedbackIsError = false;
        await InvokeAsync(StateHasChanged);
    }

    private void DismissFeedback() => FeedbackMessage = string.Empty;

    // Confirmations clear themselves so they never describe an earlier action; errors stay until dismissed.
    // Each published message gets a generation so an older timer can't dismiss a newer, identical one.
    private void ScheduleFeedbackDismissal()
    {
        if (string.IsNullOrEmpty(FeedbackMessage) || _feedbackIsError || _scheduledGeneration == _feedbackGeneration)
        {
            return;
        }

        _scheduledGeneration = _feedbackGeneration;
        _ = DismissFeedbackLaterAsync(_feedbackGeneration);
    }

    private async Task DismissFeedbackLaterAsync(int generation)
    {
        await Task.Delay(_feedbackDisplayDuration);
        if (_itemModal is { IsVisible: true })
        {
            // The page is inert behind the dialog, so keep the message until the dialog closes.
            while (_itemModal is { IsVisible: true } && !_isDisposed)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
            }

            await Task.Delay(_feedbackDisplayDuration);
        }

        if (_isDisposed || generation != _feedbackGeneration || _feedbackIsError)
        {
            return;
        }

        FeedbackMessage = string.Empty;
        await InvokeAsync(StateHasChanged);
    }

    private void ToggleGridCoordination(string itemId) =>
        _gridCoordinationItemId = _gridCoordinationItemId == itemId ? null : itemId;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        ScheduleFeedbackDismissal();

        if (_focusThankYouField && _receivedTarget is not null)
        {
            _focusThankYouField = false;
            await _thankYouField.FocusAsync();
        }

        if (_focusAppliedFilters && HasActiveFilters)
        {
            _focusAppliedFilters = false;
            await _appliedFiltersHeading.FocusAsync();
        }

        if (_canEdit && !_isListeningForPaste)
        {
            _pasteListenerReference ??= DotNetObjectReference.Create(this);
            try
            {
                await JSRuntime.InvokeVoidAsync("openWishListenForProductLinkPaste", _pasteListenerKey, _pasteListenerReference);
            }
            catch (Exception)
            {
            }
            _isListeningForPaste = true;
        }

        if (_pendingInteractionItemId is not null && ViewMode == "list" && _itemListRef is not null)
        {
            var targetId = _pendingInteractionItemId;
            _pendingInteractionItemId = null;
            await _itemListRef.ExpandItemAsync(targetId);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        if (_isListeningForPaste)
        {
            try
            {
                await JSRuntime.InvokeVoidAsync("openWishStopListeningForProductLinkPaste", _pasteListenerKey);
            }
            catch (JSDisconnectedException)
            {
            }
            catch (TaskCanceledException)
            {
            }
        }

        _pasteListenerReference?.Dispose();
    }

    private string GetPriorityText(int priority) => priority switch
    {
        1 => UiText.Get("Web.HighPriority"),
        2 => UiText.Get("Web.MediumPriority"),
        3 => UiText.Get("Web.LowPriority"),
        _ => UiText.Get("Web.NoPriority")
    };
}