using Microsoft.AspNetCore.Components.Web;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Web.UI.Components.Wishlist;

namespace OpenWish.Web.UI.Components.Pages.Wishlists;

public partial class WishlistDetails
{
    private void ApplyFiltersAndSort()
    {
        var filtered = _items.AsEnumerable();

        // Apply search filter
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var query = SearchQuery.Trim().ToLower();
            filtered = filtered.Where(i =>
                (i.Name?.ToLower().Contains(query) ?? false) ||
                (i.Description?.ToLower().Contains(query) ?? false) ||
                (i.WhereToBuy?.ToLower().Contains(query) ?? false));
        }

        // Apply priority filters
        if (_priorityFilters.Any())
        {
            filtered = filtered.Where(i => i.Priority.HasValue && _priorityFilters.Contains(i.Priority.Value.ToString()));
        }

        // Apply status filters
        if (_statusFilters.Contains("reserved") != _statusFilters.Contains("unreserved"))
        {
            var showReserved = _statusFilters.Contains("reserved");
            filtered = filtered.Where(i => i.Reservations.Any() == showReserved);
        }
        if (_statusFilters.Contains("mine"))
        {
            filtered = filtered.Where(IsReservedByCurrentUser);
        }
        if (_statusFilters.Contains("commented"))
        {
            filtered = filtered.Where(i => i.Comments.Any());
        }

        // Apply price range filter
        if (MinPrice > 0 || MaxPrice < PriceCeiling)
        {
            filtered = filtered.Where(i => Currencies.Stored(i.PriceCurrency) == PriceRangeCurrencySelection && i.Price >= MinPrice && i.Price <= MaxPrice);
        }

        if (BudgetFilterActive && ValidBudget is { } budget)
        {
            filtered = filtered.Where(item => CanComparePrice(item) && item.Price <= budget);
        }

        // Apply sorting
        filtered = SortBy switch
        {
            "custom" => filtered
                .OrderByDescending(i => i.IsPinned)
                .ThenBy(i => i.OrderIndex),

            "name" => SortAscending
                ? filtered.OrderBy(i => i.Name)
                : filtered.OrderByDescending(i => i.Name),

            "priority" => SortAscending
                ? filtered.OrderBy(i => i.Priority ?? int.MaxValue)
                : filtered.OrderByDescending(i => i.Priority ?? int.MinValue),

            "price" => SortAscending
                ? filtered.OrderBy(i => i.Price is null).ThenBy(i => Currencies.Stored(i.PriceCurrency), StringComparer.Ordinal).ThenBy(i => i.Price)
                : filtered.OrderBy(i => i.Price is null).ThenBy(i => Currencies.Stored(i.PriceCurrency), StringComparer.Ordinal).ThenByDescending(i => i.Price),

            "budget" when HasBudget => SortAscending
                ? filtered.OrderBy(item => !CanComparePrice(item)).ThenBy(item => item.Price)
                : filtered.OrderBy(item => !CanComparePrice(item)).ThenByDescending(item => item.Price),

            "date" => SortAscending
                ? filtered.OrderBy(i => i.CreatedOn)
                : filtered.OrderByDescending(i => i.CreatedOn),

            _ => filtered
        };

        _filteredItems = filtered.ToList();
    }

    private int GetReservedCount()
    {
        return _items.Count(i => i.Reservations.Any());
    }

    private bool IsReservedByCurrentUser(WishlistItemModel item) =>
        !string.IsNullOrEmpty(_currentUserId) && item.Reservations.Any(r => r.UserId == _currentUserId);

    private int GetMyReservedCount() => _items.Count(IsReservedByCurrentUser);

    private void HandleCommentsChanged(ItemComments.CommentsChange change)
    {
        var item = _items.FirstOrDefault(i => i.PublicId == change.ItemPublicId);
        if (item is null)
        {
            return;
        }

        // Keep the comment stat, badges and the "commented" filter in step with the thread.
        var wasShown = _filteredItems.Contains(item);
        item.Comments = change.Comments.ToList();
        ApplyFiltersAndSort();

        if (wasShown && HasActiveFilters && !_filteredItems.Contains(item))
        {
            // The thread the user was in just left the page; say why and keep focus on the page.
            FeedbackMessage = UiText.Get("Web.CommentsOnUpdatedItIsntShownBecauseOfYourCurrentFilters", item.Name);
            _feedbackIsError = false;
            _hiddenItemFeedback = FeedbackMessage;
            _focusAppliedFilters = true;
        }
    }

    private async Task RefreshReservationsAsync()
    {
        try
        {
            var fresh = await WishlistItemService.GetWishlistItemsByPublicIdAsync(WishlistId, _currentUserId!);
            var reservationsById = fresh.ToDictionary(i => i.PublicId, i => i.Reservations);
            foreach (var item in _items)
            {
                item.Reservations = reservationsById.TryGetValue(item.PublicId, out var reservations) ? reservations : [];
            }

            ApplyFiltersAndSort();
        }
        catch (HttpRequestException)
        {
            // The reservation panel already shows the verified state; counts catch up on the next load.
        }
    }

    private string GetCoordinationLabel(WishlistItemModel item)
    {
        if (IsReservedByCurrentUser(item))
        {
            return UiText.Get("Web.YourReservation");
        }

        return item.Reservations.Any() ? UiText.Get("Web.CommentOnGift") : UiText.Get("Web.ReserveGift");
    }

    private int GetCommentCount()
    {
        return _items.Sum(i => i.Comments.Count);
    }

    private void ToggleFilters()
    {
        _showFilters = !_showFilters;
    }

    private void ToggleFilter(HashSet<string> filterSet, string value)
    {
        if (filterSet.Contains(value))
        {
            filterSet.Remove(value);
        }
        else
        {
            filterSet.Add(value);
        }
        ApplyFiltersAndSort();
    }

    private void HandleSearchKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape" && !string.IsNullOrEmpty(SearchQuery))
        {
            ClearSearch();
        }
    }

    private void ClearSearch()
    {
        SearchQuery = "";
        ApplyFiltersAndSort();
    }

    private void ClearPriceRange()
    {
        MinPrice = 0;
        MaxPrice = PriceCeiling;
        ApplyFiltersAndSort();
    }

    private void ApplyMinimumPrice()
    {
        MaxPrice = Math.Max(MinPrice, MaxPrice);
        ApplyFiltersAndSort();
    }

    private void ApplyMaximumPrice()
    {
        MinPrice = Math.Min(MinPrice, MaxPrice);
        ApplyFiltersAndSort();
    }

    private int GetActiveFilterCount()
    {
        int count = 0;
        count += _priorityFilters.Count;
        count += _statusFilters.Count;
        if (MinPrice > 0 || MaxPrice < PriceCeiling)
        {
            count++;
        }

        if (BudgetFilterActive)
        {
            count++;
        }

        return count;
    }

    private void ClearAllFilters()
    {
        SearchQuery = "";
        _priorityFilters.Clear();
        _statusFilters.Clear();
        MinPrice = 0;
        MaxPrice = PriceCeiling;
        BudgetFilterActive = false;
        ApplyFiltersAndSort();
    }

    private void ToggleBudgetFilter()
    {
        BudgetFilterActive = !BudgetFilterActive;
        ApplyFiltersAndSort();
    }

    private decimal GetMaxPrice()
    {
        if (!_items.Any())
        {
            return 1000;
        }

        var max = _items.Where(i => i.Price.HasValue && Currencies.Stored(i.PriceCurrency) == PriceRangeCurrencySelection).Select(i => i.Price!.Value).DefaultIfEmpty(1000).Max();
        return Math.Ceiling(max / 100) * 100; // Round up to nearest 100
    }

    private string GetPriceRangeLabel()
    {
        if (MinPrice == 0 && MaxPrice >= PriceCeiling)
        {
            return UiText.Get("Web.AllPrices");
        }

        return $"{UiText.Money(MinPrice, PriceRangeCurrencySelection)} - {UiText.Money(MaxPrice, PriceRangeCurrencySelection)}";
    }

    private static string GetStatusFilterLabel(string status) => status switch
    {
        "reserved" => UiText.Get("Web.Reserved"),
        "unreserved" => "Available",
        "mine" => UiText.Get("Web.ReservedByYou"),
        "commented" => UiText.Get("Web.HasComments"),
        _ => status
    };

    private bool CanComparePrice(WishlistItemModel item) =>
        item.Price.HasValue && Currencies.Stored(item.PriceCurrency) == BudgetCurrency;

    private string GetBudgetStatusText(WishlistItemModel item)
    {
        if (item.Price is not { } price || ValidBudget is not { } budget)
        {
            return UiText.Get("Web.PriceNotSet");
        }

        return !CanComparePrice(item)
            ? UiText.Get("Money.DifferentCurrency")
            : price <= budget ? UiText.Get("Web.WithinBudget") : UiText.Get("Web.OverBudget2", UiText.Money(price - budget, BudgetCurrency));
    }

    private string GetBudgetStatusClass(WishlistItemModel item) =>
        CanComparePrice(item) && ValidBudget is { } budget
            ? item.Price <= budget
                ? "budget-status budget-status-within"
                : "budget-status budget-status-over"
            : "budget-status budget-status-unknown";

    private void SortItems(string sortBy)
    {
        if (sortBy == "custom")
        {
            SortBy = "custom";
            SortAscending = true;
            ApplyFiltersAndSort();
            return;
        }

        if (SortBy == sortBy)
        {
            // Toggle sort direction
            SortAscending = !SortAscending;
        }
        else
        {
            // New sort field, default to ascending
            SortBy = sortBy;
            SortAscending = true;
        }

        ApplyFiltersAndSort();
    }
}