using Xunit;

namespace OpenWish.Shared.Tests.Accessibility;

public class InteractiveControlMarkupTests
{
    [Fact]
    public void IdeaCapture_SuggestsStoresWarnsAboutDuplicatesAndConfirmsAdditions()
    {
        var modal = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemModal.razor");
        var form = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemForm.razor");
        var page = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "AddItem.razor");
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var notice = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "DuplicateIdeaNotice.razor");
        var lists = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");

        foreach (var markup in new[] { modal, form })
        {
            Assert.Contains("@onblur=\"SuggestStore\"", markup, StringComparison.Ordinal);
            Assert.Contains("<DuplicateIdeaNotice Model=\"@Model\" ExistingItems=\"@ExistingItems\" />", markup, StringComparison.Ordinal);
        }

        Assert.Contains("role=\"status\"", notice, StringComparison.Ordinal);
        Assert.Contains("You can still add this one.", notice, StringComparison.Ordinal);
        Assert.Contains("ExistingItems=\"@_items\"", details, StringComparison.Ordinal);
        Assert.Contains("OnSubmitAndAddAnother=\"@HandleAddAnother\"", page, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"added-another-note\"", page, StringComparison.Ordinal);
        Assert.Contains("added={Uri.EscapeDataString(item.PublicId)}", page, StringComparison.Ordinal);
        Assert.Contains("item.PublicId == AddedItemId", details, StringComparison.Ordinal);
        Assert.Contains("CanUserEditWishlistByPublicIdAsync(WishlistId, userId)", page, StringComparison.Ordinal);
        Assert.Contains("protected override void OnInitialized()", page, StringComparison.Ordinal);
        Assert.DoesNotContain("OnParametersSet", page, StringComparison.Ordinal);
        Assert.DoesNotContain("added={Uri.EscapeDataString(item.Name)}", page, StringComparison.Ordinal);
        Assert.Contains("Clear shared wishlist search", lists, StringComparison.Ordinal);
        Assert.Contains("<OpenWishIcon Name=\"x-lg\" /> Clear", lists, StringComparison.Ordinal);
    }

    [Fact]
    public void CsvDownloadButtons_StayDisabledUntilTheirClickHandlersAreInteractive()
    {
        var wishlist = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var events = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "Index.razor");
        var giftPlan = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "GiftPlan", "Index.razor");

        Assert.Contains("disabled=\"@(!RendererInfo.IsInteractive)\" @onclick=\"DownloadWishlistCsv\"", wishlist, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(!RendererInfo.IsInteractive)\" @onclick=\"DownloadEventsAsync\"", events, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(_plan.ItemCount == 0 || !RendererInfo.IsInteractive)\" @onclick=\"DownloadPlanAsync\"", giftPlan, StringComparison.Ordinal);
    }

    [Fact]
    public void ConnectedItemSyncNote_DoesNotRequireAnInternalIdAfterWebAssemblyHydration()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemModal.razor");
        Assert.Contains("@if (!string.IsNullOrWhiteSpace(Model?.SourceAppName))", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Model?.Id > 0 &&", markup, StringComparison.Ordinal);
        Assert.Contains("keeps this idea in sync", markup, StringComparison.Ordinal);
        Assert.Contains("_isEditing = model is not null && !string.IsNullOrWhiteSpace(model.PublicId)", markup, StringComparison.Ordinal);
        Assert.Contains("@if (!_isEditing)", markup, StringComparison.Ordinal);
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        Assert.Contains("PublicId = item.PublicId", details, StringComparison.Ordinal);
        Assert.Contains("existingItem.PublicId == item.PublicId", details, StringComparison.Ordinal);
        Assert.Contains("UpdateWishlistItemByPublicIdAsync(WishlistId, item.PublicId, item, _currentUserId)", details, StringComparison.Ordinal);
        Assert.Contains("@key=\"item.PublicId\"", details, StringComparison.Ordinal);
        var list = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemList.razor");
        Assert.Contains("@key=\"item.PublicId\"", list, StringComparison.Ordinal);
    }

    [Fact]
    public void MobileNavigation_ExposesAndSynchronizesItsDisclosureState()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Layout", "NavMenu.razor");
        var script = ReadComponent("OpenWish.Web", "wwwroot", "app.js");

        Assert.Contains("aria-label=\"Navigation menu\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"primary-navigation\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-expanded=\"false\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"primary-navigation\"", markup, StringComparison.Ordinal);
        Assert.Contains("document.addEventListener(\"change\"", script, StringComparison.Ordinal);
        Assert.Contains("event.target.matches(\".navbar-toggler\")", script, StringComparison.Ordinal);
        Assert.Contains("syncNavigationDisclosure(navigationToggle);", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Integrations_AreDiscoverableAndExplainAppAndMcpSetup()
    {
        var navMenu = ReadComponent("OpenWish.Web", "Components", "Layout", "NavMenu.razor");
        var accountMenu = ReadComponent("OpenWish.Web", "Components", "Account", "Shared", "ManageNavMenu.razor");
        var page = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "ConnectedApps.razor");

        Assert.Contains("href=\"Account/Manage/ConnectedApps\"", navMenu, StringComparison.Ordinal);
        Assert.Contains("<span>Integrations</span>", navMenu, StringComparison.Ordinal);
        Assert.Contains("Match=\"@(IsIntegrationsPage ? NavLinkMatch.All : NavLinkMatch.Prefix)\"", navMenu, StringComparison.Ordinal);
        Assert.Contains("\"Account/Manage/ConnectedApps\"", navMenu, StringComparison.Ordinal);
        Assert.Contains("\"Integrations\", \"link-45deg\", \"/Account/Manage/ConnectedApps\"", accountMenu, StringComparison.Ordinal);
        Assert.Contains("Read the app developer guide", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/llms.txt\"", page, StringComparison.Ordinal);
        Assert.Contains("OpenWishSettings__Integrations__Mcp__Enabled", page, StringComparison.Ordinal);
        Assert.Contains("sign in to OpenWish and choose its lists", page, StringComparison.Ordinal);
        Assert.Contains("PageSections Label=\"Integration sections\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void IntegrationListPicker_IsSharedBoundedAndProgressivelyEnhanced()
    {
        var picker = ReadComponent("OpenWish.Web", "Components", "Shared", "IntegrationWishlistPicker.razor");
        var css = ReadComponent("OpenWish.Web", "Components", "Shared", "IntegrationWishlistPicker.razor.css");
        var page = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "ConnectedApps.razor");
        var consent = ReadComponent("OpenWish.Web", "Components", "Pages", "Integrations", "ConnectApp.razor");
        var script = ReadComponent("OpenWish.Web", "wwwroot", "app.js");
        var initializer = ReadComponent("OpenWish.Web", "wwwroot", "OpenWish.Web.lib.module.js");

        Assert.Contains("<IntegrationWishlistPicker", page, StringComparison.Ordinal);
        Assert.Contains("<IntegrationWishlistPicker", consent, StringComparison.Ordinal);
        Assert.Contains("else if (editing)", page, StringComparison.Ordinal);
        Assert.Contains("@layout OpenWish.Web.Components.Layout.MainLayout", page, StringComparison.Ordinal);
        Assert.Contains("<PageHeader Title=\"Integrations\"", page, StringComparison.Ordinal);
        Assert.Contains("data-picker-tools", picker, StringComparison.Ordinal);
        Assert.Contains("aria-controls=", picker, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", picker, StringComparison.Ordinal);
        Assert.Contains("name=\"wishlist\"", picker, StringComparison.Ordinal);
        Assert.Contains("max-height: 18rem", css, StringComparison.Ordinal);
        Assert.Contains("overflow-y: auto", css, StringComparison.Ordinal);
        Assert.Contains("selectedIds.has(option.value)", script, StringComparison.Ordinal);
        Assert.DoesNotContain("option.querySelector('input[name=\"wishlist\"]').disabled", script, StringComparison.Ordinal);
        Assert.Contains("'enhancedload'", initializer, StringComparison.Ordinal);
        Assert.Contains("data-copy-feedback=\"mcp-copy-status\"", page, StringComparison.Ordinal);
        Assert.Contains("button.dataset.copyError", script, StringComparison.Ordinal);
        Assert.Contains("data-copy-error=\"Could not copy. Select the address", page, StringComparison.Ordinal);
        var pageCss = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "ConnectedApps.razor.css");
        Assert.Contains(".connected-apps-copy-status:empty {\n    margin: 0;", pageCss, StringComparison.Ordinal);
        Assert.Contains("scroll-margin-top: 5rem;", pageCss, StringComparison.Ordinal);
    }

    [Fact]
    public void Dashboard_PersistsEachHydratedContentSection()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Home.razor");

        Assert.Contains("[PersistentState]\n    public List<DashboardWishlistCard>? FeaturedWishlists { get; set; }", markup, StringComparison.Ordinal);
        Assert.Contains("[PersistentState]\n    public List<DashboardEventCard>? Events { get; set; }", markup, StringComparison.Ordinal);
        Assert.Contains("[PersistentState]\n    public int? UpcomingEventCount { get; set; }", markup, StringComparison.Ordinal);
        Assert.Contains("[PersistentState]\n    public int? PendingFriendRequestCount { get; set; }", markup, StringComparison.Ordinal);
        Assert.Contains("[PersistentState]\n    public int? PendingEventInvitationCount { get; set; }", markup, StringComparison.Ordinal);
        Assert.Contains("if (HasLoadedDashboard)", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Dashboard_PrioritizesFirstWishlistOnlyAfterLoadingAnEmptyCollection()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Home.razor");

        Assert.Contains("private bool IsFirstWishlist => FeaturedWishlists?.Count == 0;", markup, StringComparison.Ordinal);
        Assert.Contains("IsFirstWishlist ? \"action-tile-primary\" : string.Empty", markup, StringComparison.Ordinal);
        Assert.Contains("IsFirstWishlist ? string.Empty : \"action-tile-primary\"", markup, StringComparison.Ordinal);
        Assert.Contains("IsFirstWishlist ? \"Create your first wishlist\" : \"New wishlist\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistIndex_ConnectsTabsAndDiscoveryControlsToTheirContent()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");

        Assert.Contains("aria-controls=\"my-wishlists-panel\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"friends-wishlists-panel\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"tabpanel\"", markup, StringComparison.Ordinal);
        Assert.Contains("hidden=\"@(activeTab != \"my-wishlists\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("hidden=\"@(activeTab != \"friends-wishlists\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"wishlist-search\"", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"wishlist-filter\"", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"wishlist-sort\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-live=\"polite\"", markup, StringComparison.Ordinal);
        Assert.Contains("@UiText.Plural(\"Wishlist.FoundCount\", filteredWishlists?.Count ?? 0)", markup, StringComparison.Ordinal);
        Assert.Contains("filteredWishlists = filtered.ToList();", markup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"wishlist-pulse-title\"", markup, StringComparison.Ordinal);
        Assert.Contains("Ideas saved", markup, StringComparison.Ordinal);
        Assert.Contains("@TotalWishlistItemCount", markup, StringComparison.Ordinal);
        Assert.Contains("@SharedWishlistCount", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistDiscovery_UpdatesImmediatelyAndProvidesAClearAction()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");

        Assert.Contains("aria-controls=\"wishlist-results\"", markup, StringComparison.Ordinal);
        Assert.Contains("@bind:event=\"oninput\" @bind:after=\"HandleSearch\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Clear wishlist search\"", markup, StringComparison.Ordinal);
        Assert.Contains("<div id=\"wishlist-results\">", markup, StringComparison.Ordinal);
        Assert.Contains("No wishlists found.</p>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistTabs_KeepOneTabInTheTabOrderAndSupportArrowHomeEndKeys()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");
        var script = ReadComponent("OpenWish.Web", "wwwroot", "app.js");

        Assert.Contains("tabindex=\"@(activeTab == \"my-wishlists\" ? 0 : -1)\"", markup, StringComparison.Ordinal);
        Assert.Contains("tabindex=\"@(activeTab == \"friends-wishlists\" ? 0 : -1)\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-selected=\"@(activeTab == \"my-wishlists\" ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-selected=\"@(activeTab == \"friends-wishlists\" ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("@onkeydown=\"HandleTabKeyDown\"", markup, StringComparison.Ordinal);
        Assert.Contains("\"ArrowRight\" or \"ArrowLeft\"", markup, StringComparison.Ordinal);
        Assert.Contains("\"Home\" => \"my-wishlists\"", markup, StringComparison.Ordinal);
        Assert.Contains("\"End\" => \"friends-wishlists\"", markup, StringComparison.Ordinal);
        Assert.Contains("_pendingTabFocus = target;", markup, StringComparison.Ordinal);
        Assert.Contains("_friendsWishlistsTab).FocusAsync()", markup, StringComparison.Ordinal);
        Assert.Contains("event.target.closest(\"#wishlistTabs [role='tab'], .events-tabs [role='tab']\")", script, StringComparison.Ordinal);
        Assert.Contains("[\"ArrowLeft\", \"ArrowRight\", \"Home\", \"End\"].includes(event.key)", script, StringComparison.Ordinal);
        Assert.Contains("event.preventDefault();", script, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistDiscovery_DistinguishesNoListsFromNoMatches()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");
        var cardMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistCard.razor");

        Assert.Contains("TotalWishlistCount == 0", markup, StringComparison.Ordinal);
        Assert.Contains("Start your first wishlist", markup, StringComparison.Ordinal);
        Assert.Contains("No matching wishlists", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"ClearDiscovery\"", markup, StringComparison.Ordinal);
        Assert.Contains("filterBy = \"all\";", markup, StringComparison.Ordinal);
        Assert.Contains("ShowOwner=\"false\"", markup, StringComparison.Ordinal);
        Assert.Contains("ShowOwner &&", cardMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistDetails_PrioritizesAddAndExplainsPrivacy()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor.css");

        Assert.Contains("Only you can see this list", markup, StringComparison.Ordinal);
        Assert.Contains("Copy link", markup, StringComparison.Ordinal);
        Assert.Contains("<button class=\"stat-card stat-action\"", markup, StringComparison.Ordinal);
        Assert.Contains("No ideas shared yet", markup, StringComparison.Ordinal);
        Assert.Contains("GetCoordinationLabel(item)", markup, StringComparison.Ordinal);
        Assert.Contains("ToggleGridCoordination(item.PublicId)", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"item-coordination-", markup, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"stale-ideas\"", markup, StringComparison.Ordinal);
        Assert.Contains("MaxPrice = PriceCeiling;", markup, StringComparison.Ordinal);
        Assert.Contains("StatusFilters.Contains(\"reserved\") != StatusFilters.Contains(\"unreserved\")", markup, StringComparison.Ordinal);
        Assert.Contains("Math.Max(MinPrice, MaxPrice)", markup, StringComparison.Ordinal);
        Assert.Contains("Math.Min(MinPrice, MaxPrice)", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"fab\"", markup, StringComparison.Ordinal);
        Assert.Contains("position: static;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistDetails_ShowsShoppersTheirOwnReservationsAndKeepsCountsCurrent()
    {
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var list = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemList.razor");
        var badge = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "ReservationBadge.razor");
        var reservation = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "ItemReservation.razor");

        Assert.Contains("Reserved by you", details, StringComparison.Ordinal);
        Assert.Contains("StatusFilters.Contains(\"mine\")", details, StringComparison.Ordinal);
        Assert.Contains("OnReservationChanged=\"@RefreshReservationsAsync\"", details, StringComparison.Ordinal);
        Assert.Contains("<ReservationBadge", list, StringComparison.Ordinal);
        Assert.Contains("!IsOwner && Item.Reservations.Count > 0", badge, StringComparison.Ordinal);
        Assert.Contains("OnReservationChanged.InvokeAsync()", reservation, StringComparison.Ordinal);
        Assert.Contains("Someone else reserved this item first", reservation, StringComparison.Ordinal);
        Assert.Contains("key == _loadedKey", reservation, StringComparison.Ordinal);
        Assert.DoesNotContain("MM/dd/yyyy", reservation, StringComparison.Ordinal);
        Assert.Contains("ReservationVersion", reservation, StringComparison.Ordinal);
        Assert.Contains("ReservationVersion=\"@GetReservationVersion(item)\"", list, StringComparison.Ordinal);
        Assert.Contains("item.Reservations = reservationsById", details, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistDetails_KeepsActiveFiltersVisibleAndEasyToRemove()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor.css");

        Assert.Contains("id=\"applied-filters-title\"", markup, StringComparison.Ordinal);
        Assert.Contains("Showing a filtered view", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"applied-filter-list\" aria-label=\"Active filters\"", markup, StringComparison.Ordinal);
        Assert.Contains("Search: @SearchQuery", markup, StringComparison.Ordinal);
        Assert.Contains("Remove search filter", markup, StringComparison.Ordinal);
        Assert.Contains("GetStatusFilterLabel(status)", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"ClearPriceRange\"", markup, StringComparison.Ordinal);
        Assert.Contains("Nothing matches \"@SearchQuery\"", markup, StringComparison.Ordinal);
        Assert.Contains("Show all ideas", markup, StringComparison.Ordinal);
        Assert.Contains("Clear all filters", markup, StringComparison.Ordinal);
        Assert.Contains("private void ClearPriceRange()", markup, StringComparison.Ordinal);
        Assert.Contains("private static string GetStatusFilterLabel", markup, StringComparison.Ordinal);
        Assert.Contains(".applied-filter-list", styles, StringComparison.Ordinal);
        Assert.Contains(".applied-filter", styles, StringComparison.Ordinal);
        Assert.Contains("max-width: 100%;", styles, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere;", styles, StringComparison.Ordinal);
        Assert.Contains(".coordination-action", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistDetails_OffersBudgetAwareShoppingControls()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var listMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemList.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor.css");

        var budget = ReadComponent("OpenWish.Shared", "Models", "GiftBudget.cs");

        Assert.Contains("[SupplyParameterFromQuery(Name = \"budget\")]", markup, StringComparison.Ordinal);
        Assert.Contains("public string? BudgetQuery", markup, StringComparison.Ordinal);
        Assert.Contains("GiftBudget.Parse(BudgetQuery)", markup, StringComparison.Ordinal);
        Assert.Contains("Shopping with a @BudgetDisplay budget", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"wishlist-budget-filter\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(BudgetFilterActive ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("ToggleBudgetFilter", markup, StringComparison.Ordinal);
        Assert.Contains("protected override void OnParametersSet()", markup, StringComparison.Ordinal);
        Assert.Contains("_appliedBudgetQuery == (BudgetQuery, BudgetCurrencyQuery)", markup, StringComparison.Ordinal);
        Assert.Contains("ApplyBudgetQuery();", markup, StringComparison.Ordinal);
        Assert.Contains("BudgetFilterActive = HasBudget && PricedItemCount > 0;", markup, StringComparison.Ordinal);
        Assert.Contains("!HasBudget && SortBy == \"budget\"", markup, StringComparison.Ordinal);
        Assert.Contains("Budget=\"ValidBudget\"", markup, StringComparison.Ordinal);
        Assert.Contains("filtered.Where(item => CanComparePrice(item) && item.Price <= budget)", markup, StringComparison.Ordinal);
        Assert.Contains("Budget fit", markup, StringComparison.Ordinal);
        Assert.Contains("@if (HasBudget)", markup, StringComparison.Ordinal);
        Assert.Contains("OrderBy(item => !CanComparePrice(item))", markup, StringComparison.Ordinal);
        Assert.Contains("Within budget", markup, StringComparison.Ordinal);
        Assert.Contains("Price not set", markup, StringComparison.Ordinal);
        Assert.Contains("<th>Budget</th>", listMarkup, StringComparison.Ordinal);
        Assert.Contains("budget-status-within", styles, StringComparison.Ordinal);
        Assert.Contains("budget-status-over", styles, StringComparison.Ordinal);
        Assert.Contains("MaximumAmount = Currencies.MaximumAmount", budget, StringComparison.Ordinal);
        Assert.Contains("NumberStyles.AllowLeadingWhite", budget, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistCapture_StaysSteadyAndTellsTheTruthAboutWhatHappened()
    {
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor.css");
        var modal = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemModal.razor");

        Assert.Contains("HandleSearchKeyDown", details, StringComparison.Ordinal);
        Assert.Contains("args.Key == \"Escape\"", details, StringComparison.Ordinal);
        Assert.Contains("feedback-banner", details, StringComparison.Ordinal);
        Assert.Contains("position: sticky", styles, StringComparison.Ordinal);
        Assert.Contains("ScheduleFeedbackDismissal", details, StringComparison.Ordinal);
        Assert.Contains("ShareableUrl.FromCurrentUri(NavigationManager.Uri)", details, StringComparison.Ordinal);
        Assert.Contains("Link copied", details, StringComparison.Ordinal);
        Assert.Contains("It isn't shown because of your current filters.", details, StringComparison.Ordinal);
        Assert.Contains("Show all ideas", details, StringComparison.Ordinal);
        Assert.Contains("<AddItemSplitButton", modal, StringComparison.Ordinal);
        Assert.Contains("PrepareForNextItem", modal, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistItemEntry_OffersOptionalImportAndClearPrivacyGuidance()
    {
        var form = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemForm.razor");
        var modal = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemModal.razor");
        var list = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemList.razor");
        var importer = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "ProductLinkImporter.razor");
        var import = ReadComponent("OpenWish.Shared", "Products", "ProductImport.cs");

        Assert.Contains("Have a product link?", form, StringComparison.Ordinal);
        Assert.Contains("<ProductLinkImporter Model=\"@Model\"", form, StringComparison.Ordinal);
        Assert.Contains("<ProductLinkImporter Model=\"@Model\"", modal, StringComparison.Ordinal);
        Assert.Contains("ProductLink.TryParse(text, out var sharedLink)", importer, StringComparison.Ordinal);
        Assert.Contains("The link is still here", importer, StringComparison.Ordinal);
        Assert.Contains("No product details were found. The product link is ready", import, StringComparison.Ordinal);
        Assert.Contains("<option value=\"\">No priority</option>", form, StringComparison.Ordinal);
        Assert.Contains("Only you can see private ideas", form, StringComparison.Ordinal);
        Assert.Contains("Only you can see private ideas", modal, StringComparison.Ordinal);
        Assert.Contains("id=\"wishlist-item-form\"", modal, StringComparison.Ordinal);
        Assert.Contains("type=\"submit\" form=\"wishlist-item-form\"", modal, StringComparison.Ordinal);
        Assert.Contains("data-label=\"Description\"", list, StringComparison.Ordinal);
        Assert.Contains("gift options for {item.Name}", list, StringComparison.Ordinal);
    }

    [Fact]
    public void FriendsWishlistDiscovery_ExplainsBothSharedAndEmptyStates()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");

        Assert.Contains("Shared with you", markup, StringComparison.Ordinal);
        Assert.Contains("Manage friends", markup, StringComparison.Ordinal);
        Assert.Contains("Nothing shared with you yet", markup, StringComparison.Ordinal);
        Assert.Contains("Find friends", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void FriendInvitations_ConnectGuidanceValidationAndFeedback()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Social", "FriendSearch.razor");

        Assert.Contains("aria-describedby=\"emailInvitesHelp\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-invalid=\"@(_error ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("@oninput=\"UpdateInviteEmails\"", markup, StringComparison.Ordinal);
        Assert.Contains("string.IsNullOrWhiteSpace(inviteEmails)", markup, StringComparison.Ordinal);
        Assert.Contains("alert alert-danger mt-3\" role=\"alert\"", markup, StringComparison.Ordinal);
        Assert.Contains("alert alert-success mt-3\" role=\"status\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationFlyout_ExposesDisclosureStateAndDialogContext()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "NotificationFlyout.razor");

        Assert.Contains("aria-expanded=\"@(_isVisible ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"notification-flyout\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"dialog\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-modal=\"true\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"notification-flyout-title\"", markup, StringComparison.Ordinal);
        Assert.Contains("!_showDeleteConfirmation && !string.IsNullOrWhiteSpace(_errorMessage)", markup, StringComparison.Ordinal);
        Assert.Contains("openWishActivateDialog\", \"notification-flyout\"", markup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-close", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationFlyout_MarksReadDeliberatelyAndShowsTruthfulState()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "NotificationFlyout.razor");

        Assert.DoesNotContain("@onmouseenter", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("@ontouchstart", markup, StringComparison.Ordinal);
        Assert.Contains("notification-mark-read", markup, StringComparison.Ordinal);
        Assert.Contains("OpenNotification(notification, action.NavigateTo!)", markup, StringComparison.Ordinal);
        Assert.Contains("NotificationTime.Describe", markup, StringComparison.Ordinal);
        Assert.Contains("GetInvitationOutcome", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"ShowMore\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationDeletion_ProvidesAFocusSafeDestructiveConfirmation()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "NotificationFlyout.razor");

        Assert.Contains("id=\"notification-delete-dialog\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-modal=\"true\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"notification-delete-description\"", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"notification-modal-backdrop\" aria-hidden=\"true\"", markup, StringComparison.Ordinal);
        Assert.Contains("This cannot be undone.", markup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-initial-focus", markup, StringComparison.Ordinal);
        Assert.Contains("Keep notification", markup, StringComparison.Ordinal);
        Assert.Contains("openWishDeactivateDialog\", \"notification-delete-dialog\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationUpdates_ExposeBusySuccessAndFailureStates()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "NotificationFlyout.razor");

        Assert.Contains("aria-busy=\"@_isMarkingRead\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@IsNotificationProcessing(notification.PublicId)\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\" aria-live=\"polite\"", markup, StringComparison.Ordinal);
        Assert.Contains("All notifications marked as read.", markup, StringComparison.Ordinal);
        Assert.Contains("The invitation could not be updated. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("Unable to delete notification {NotificationPublicId}", markup, StringComparison.Ordinal);
        Assert.Contains("catch (Exception ex) when (ex is not OperationCanceledException)", markup, StringComparison.Ordinal);
        Assert.Contains("openWishFocusElement\", \"notification-close-button\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("// Handle gracefully", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("// swallow for now", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistItemInteractions_ExposeTheirExpandedStateAndContent()
    {
        var listMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemList.razor");
        var cardMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemCard.razor");

        Assert.Contains("aria-expanded=\"@ExpandedInteractions.Contains(item.PublicId)\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("id=\"item-interactions-@item.PublicId\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("hidden=\"@(!ExpandedInteractions.Contains(item.PublicId))\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-expanded=\"@ShowReservation\"", cardMarkup, StringComparison.Ordinal);
        Assert.Contains("id=\"item-reservation-@Item.PublicId\"", cardMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-expanded=\"@ShowComments\"", cardMarkup, StringComparison.Ordinal);
        Assert.Contains("id=\"item-comments-@Item.PublicId\"", cardMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventDeletionConfirmation_HasAnAccessibleDestructiveDialogDescription()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "ManageEvent.razor");

        Assert.Contains("<Dialog @ref=\"_deleteDialog\"", markup, StringComparison.Ordinal);
        Assert.Contains("Title=\"Delete event\"", markup, StringComparison.Ordinal);
        Assert.Contains("DescriptionId=\"delete-event-dialog-description\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventInvitationFilters_ExposeTheirStateAndMatchingResults()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventInvitations.razor");

        Assert.Contains("aria-label=\"Filter invitations by status\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(_filter == \"All\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"event-invitations-list\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"event-invitations-list\"", markup, StringComparison.Ordinal);
        Assert.Contains("@FilteredInvitationCountMessage", markup, StringComparison.Ordinal);
        Assert.Contains("UiText.Plural($\"Invitations.Shown.{FilterKey(_filter)}\", FilteredInvitations.Count())", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventInvitationSecondaryActions_StartCollapsedAndFitNarrowPanels()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventInvitations.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventInvitations.razor.css");

        Assert.Contains("<details class=\"invitation-actions-disclosure\">", markup, StringComparison.Ordinal);
        Assert.Contains("<summary aria-label=\"@($\"More actions for {GetInvitationDisplayName(invitation)}\")\">More actions</summary>", markup, StringComparison.Ordinal);
        Assert.Contains("<div class=\"invitation-actions-menu\">", markup, StringComparison.Ordinal);
        Assert.Contains("container-type: inline-size;", styles, StringComparison.Ordinal);
        Assert.Contains("@container (max-width: 520px)", styles, StringComparison.Ordinal);
        Assert.DoesNotContain("@media (max-width: 576px) {\n    .invitation-filters", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void EventInvitationDialogs_ExposeTitlesTabsAndSearchLabels()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventInvitations.razor");

        Assert.Contains("aria-labelledby=\"remove-participant-dialog-title\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"remove-participant-dialog-description\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"event-invite-email-panel\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"tabpanel\"", markup, StringComparison.Ordinal);
        Assert.Contains("hidden=\"@(_inviteMode != \"email\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("hidden=\"@(_inviteMode != \"friends\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"event-invite-friend-search\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PendingInvitationDecline_IdentifiesItsConfirmationControls()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "PendingInvitations.razor");

        Assert.Contains("aria-controls=\"decline-invitation-@invitation.PublicId\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Confirm declining @invitation.Event?.Name ?? UiText.Get(\"Web.ThisEvent\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-expanded=\"true\"", markup, StringComparison.Ordinal);
        Assert.Contains("Keep invitation", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Declining...</span>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventList_LoadFailureIsDistinctFromAnEmptyList()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "Index.razor");

        Assert.Contains("_events == null && _isLoading", markup, StringComparison.Ordinal);
        Assert.Contains("Your events could not be loaded. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RetryLoadAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventList_RefreshFailurePreservesLoadedEvents()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "Index.razor");

        Assert.Contains("var events = (await EventService.GetUserEventsAsync(_userId)).ToList();", markup, StringComparison.Ordinal);
        Assert.Contains("_events = events;", markup, StringComparison.Ordinal);
        Assert.Contains("The events already shown are still available.", markup, StringComparison.Ordinal);
        Assert.Contains("LoadEventsAsync(announceRefresh: true)", markup, StringComparison.Ordinal);
        Assert.Contains("var loadVersion = ++_loadVersion;", markup, StringComparison.Ordinal);
        Assert.Contains("if (loadVersion != _loadVersion)", markup, StringComparison.Ordinal);
        Assert.Contains("if (loadVersion == _loadVersion)", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PendingInvitations_LoadFailureIsVisibleAndRetryable()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "PendingInvitations.razor");

        Assert.Contains("!string.IsNullOrWhiteSpace(_loadError)", markup, StringComparison.Ordinal);
        Assert.Contains("Pending invitations could not be loaded. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"LoadInvitations\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@(_isLoading ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PendingInvitationAcceptance_RetainsFailedInvitations()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "PendingInvitations.razor");

        Assert.Contains("if (!success)", markup, StringComparison.Ordinal);
        Assert.Contains("could not be accepted. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("AcceptEventInvitationByPublicIdAsync(invitation.PublicId", markup, StringComparison.Ordinal);
        Assert.Contains("_invitations?.RemoveAll(i => i.PublicId == invitation.PublicId);", markup, StringComparison.Ordinal);
        Assert.Contains("IsProcessing(invitation.PublicId)", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("IsProcessing(invitation.Id)", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Accepting...</span>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PendingInvitationDecline_RetainsFailedInvitations()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "PendingInvitations.razor");

        Assert.Contains("could not be declined. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("RejectEventInvitationByPublicIdAsync(invitation.PublicId", markup, StringComparison.Ordinal);
        Assert.Contains("_pendingDeclinePublicId = null;", markup, StringComparison.Ordinal);
        Assert.Contains("_statusMessage = $\"{GetEventName(invitation)} declined.\"", markup, StringComparison.Ordinal);
        Assert.Contains("Logger.LogError(ex, \"Failed to decline event invitation {InvitationPublicId}.\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventWishlists_ExposeRecoverableLoadingAndRemovalStates()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventWishlistManager.razor");

        Assert.Contains("for=\"event-wishlist-select\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"event-wishlist-select\"", markup, StringComparison.Ordinal);
        Assert.Contains("DescriptionId=\"remove-wishlist-dialog-description\"", markup, StringComparison.Ordinal);
        Assert.Contains("<Dialog @ref=\"_removeDialog\"", markup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-initial-focus", markup, StringComparison.Ordinal);
        Assert.Contains("if (await HandleDetachWishlistAsync", markup, StringComparison.Ordinal);
        Assert.Contains("!_hasLoaded && !string.IsNullOrWhiteSpace(_loadErrorMessage)", markup, StringComparison.Ordinal);
        Assert.Contains("We couldn't load event wishlists. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"LoadWishlistsAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("BuildParticipantGroups() is not { Count: > 0 } participantGroups", markup, StringComparison.Ordinal);
        Assert.Contains("@foreach (var participant in participantGroups)", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"event-participant-list\"", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"event-participant-header\"", markup, StringComparison.Ordinal);
        Assert.Contains("PublicDisplayName.ForGiftRecipient(participant.User.UserName, participant.GuestDisplayName)", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"event-wishlist-actions\"", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"text-muted small event-wishlist-share-target\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"btn-group\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void GiftExchangePairingRules_KeepVisibleLabelsConnectedToSelectors()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeManager.razor");

        Assert.Contains("for=\"pairing-rule-source\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"pairing-rule-source\"", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"pairing-rule-target\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"pairing-rule-target\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void GiftExchangeForm_OffersAStyleChoiceAndContextualGuidance()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventForm.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventForm.razor.css");

        Assert.Contains("Choose an exchange style", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Gift exchange style\"", markup, StringComparison.Ordinal);
        Assert.Contains("Secret Santa", markup, StringComparison.Ordinal);
        Assert.Contains("Gift exchange", markup, StringComparison.Ordinal);
        Assert.Contains("placeholder=\"@EventNamePlaceholder\"", markup, StringComparison.Ordinal);
        Assert.Contains("Suggested budget per gift", markup, StringComparison.Ordinal);
        Assert.Contains(".exchange-style-options", styles, StringComparison.Ordinal);
        Assert.Contains("grid-template-columns: repeat(auto-fit, minmax(min(100%, 14rem), 1fr));", styles, StringComparison.Ordinal);
        Assert.DoesNotContain("min-height: 8rem;", styles, StringComparison.Ordinal);
        Assert.DoesNotContain("min-height: 5.75rem;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistItemSearch_HasALabelClearNameAndLiveResultCount()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");

        Assert.Contains("for=\"wishlist-item-search\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Clear wishlist item search\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"wishlist-items\"", markup, StringComparison.Ordinal);
        Assert.Contains("@bind:after=\"ApplyFiltersAndSort\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\" aria-live=\"polite\"", markup, StringComparison.Ordinal);
        Assert.Contains("@FilteredItemCountMessage", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistFilters_ExposeDisclosureAndSelectedStates()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");

        Assert.Contains("aria-expanded=\"@(_showFilters ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"wishlist-filters\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"wishlist-filters\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"priority-filter-label\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"status-filter-label\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(PriorityFilters.Contains", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(StatusFilters.Contains", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Minimum price\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Maximum price\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistSorting_ExposesItsCurrentSelection()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");

        Assert.Contains("aria-labelledby=\"wishlist-sort-label\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"wishlist-sort-label\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(SortBy == \"priority\" ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(SortBy == \"price\" ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(SortBy == \"name\" ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(SortBy == \"date\" ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistViewSwitcher_ExposesItsCurrentView()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");

        Assert.Contains("role=\"group\" aria-label=\"Wishlist view\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Grid view\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(ViewMode == \"grid\" ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"List view\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"@(ViewMode == \"list\" ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistItemDeletion_UsesOneFocusSafeFailureAwareDialog()
    {
        var detailsMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var listMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemList.razor");
        var dialogMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistDeleteDialog.razor");

        Assert.Contains("id=\"delete-wishlist-item-@item.PublicId\"", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("id=\"delete-wishlist-item-@item.PublicId\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("OnDelete=\"@ShowItemDeleteDialogAsync\"", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("await _deleteDialog.ShowAsync(", detailsMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("InvokeAsync<bool>(\"confirm\"", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("ReturnFocusElementId=\"@_returnFocusElementId\"", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("DescriptionId=\"@_descriptionId\"", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("CanClose=\"@(!IsBusy)\"", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-initial-focus", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\">@ErrorMessage", dialogMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistItemDeletion_PreventsDuplicatesAndPreservesPageState()
    {
        var detailsMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var dialogMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistDeleteDialog.razor");
        var httpClientMarkup = ReadComponent("OpenWish.Web.Client", "Services", "WishlistHttpClientService.cs")
            .ReplaceLineEndings("\n");
        var serviceMarkup = ReadComponent("OpenWish.Application", "Services", "WishlistService.cs");

        Assert.Contains("if (_isDeletingItem || _itemPendingDeletion is null)", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@IsBusy\"", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@IsBusy\"", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("Deleting...", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("_items.RemoveAll(existingItem => existingItem.PublicId == item.PublicId);", detailsMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("await LoadItems();\n            _feedbackMessage", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("Check your connection and try again.", detailsMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("Error: {ex.Message}", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains(
            "var response = await _httpClient.DeleteAsync($\"{BaseUrl}/{wishlistPublicId}/items/{itemId}\");\n" +
            "        response.EnsureSuccessStatusCode();\n" +
            "        return true;",
            httpClientMarkup,
            StringComparison.Ordinal);
        Assert.Contains("var deletedCount = await context.WishlistItems", serviceMarkup, StringComparison.Ordinal);
        Assert.Contains("i.Id == itemId && !i.Deleted", serviceMarkup, StringComparison.Ordinal);
        Assert.Contains("await context.Database.BeginTransactionAsync()", serviceMarkup, StringComparison.Ordinal);
        Assert.Contains("GetWishlistItemForUpdateAsync(context, wishlistId, itemId)", serviceMarkup, StringComparison.Ordinal);
        Assert.Contains("FOR UPDATE", serviceMarkup, StringComparison.Ordinal);
        Assert.Contains("if (deletedCount > 0 && wishlist != null)", serviceMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistItemImport_LabelsUrlFieldsAndDialog()
    {
        var formMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemForm.razor");
        var modalMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemModal.razor");
        var importerMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "ProductLinkImporter.razor");
        var dialogScript = ReadComponent("OpenWish.Web", "wwwroot", "app.js");

        Assert.Contains("<label for=\"@InputId\" class=\"form-label\">Product URL</label>", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"@HelpId\"", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("<div id=\"@HelpId\" class=\"form-text\">", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("private string HelpId => $\"{InputId}-help\";", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("@oninput=\"UpdateImportUrl\"", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("type=\"url\"", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@(_isImporting ? \"true\" : \"false\")\"", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(_isImporting || Disabled || string.IsNullOrWhiteSpace(ImportUrl))\"", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("@attributes=\"InputAttributes\"", importerMarkup, StringComparison.Ordinal);
        var seedIndex = importerMarkup.IndexOf("var seed = ProductImport.SeedLink(Model, link);", StringComparison.Ordinal);
        Assert.InRange(seedIndex, 0, importerMarkup.IndexOf("await ProductService.TryScrapeProductFromUrl", StringComparison.Ordinal));
        Assert.Contains("ProductImport.Apply(Model, link, product, seed, CurrencyOptions.DefaultCurrency)", importerMarkup, StringComparison.Ordinal);
        var imageErrorHandler = importerMarkup[importerMarkup.IndexOf("private async Task HandleImageError()", StringComparison.Ordinal)..];
        Assert.Contains("@if (RendererInfo.IsInteractive && !string.IsNullOrWhiteSpace(Model.Image) && !_imageFailed)", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("var isNewItem = !IsSavedItem;", imageErrorHandler, StringComparison.Ordinal);
        Assert.Contains("if (isNewItem || importedHere)", imageErrorHandler, StringComparison.Ordinal);
        Assert.Contains("Model.Image = null;", imageErrorHandler, StringComparison.Ordinal);
        Assert.Contains("InputId=\"product-url-import\"", formMarkup, StringComparison.Ordinal);
        Assert.Contains("Disabled=\"@IsSubmitting\"", formMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@(IsBusy ? \"true\" : \"false\")\"", formMarkup, StringComparison.Ordinal);
        Assert.Contains("<button type=\"submit\" class=\"btn btn-primary\" disabled=\"@(IsBusy || !RendererInfo.IsInteractive)\">", formMarkup, StringComparison.Ordinal);
        Assert.Contains("private bool IsBusy => IsSubmitting || _isImporting;", formMarkup, StringComparison.Ordinal);
        Assert.Contains("role=\"dialog\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-modal=\"true\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"wishlist-item-dialog-title\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("InputId=\"product-url-import-modal\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("@bind-IsImporting=\"_isImporting\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-initial-focus=\"true\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("<span>Save changes</span>", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("<AddItemSplitButton Form=\"wishlist-item-form\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("openWishActivateDialog", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("openWishDeactivateDialog", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-background-allowed", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("IAsyncDisposable", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("event.key === \"Escape\"", dialogScript, StringComparison.Ordinal);
        Assert.Contains("event.key !== \"Tab\"", dialogScript, StringComparison.Ordinal);
        Assert.Contains("dialog.querySelector(\"[data-dialog-initial-focus]\")", dialogScript, StringComparison.Ordinal);
        Assert.Contains("existingState?.dialog.isConnected", dialogScript, StringComparison.Ordinal);
        Assert.Contains("sibling.inert = true", dialogScript, StringComparison.Ordinal);
        Assert.Contains("restoreDialogBackground", dialogScript, StringComparison.Ordinal);
        Assert.Contains("state.previouslyFocused?.isConnected", dialogScript, StringComparison.Ordinal);
    }

    [Fact]
    public void ProductCapture_OffersQuickAddShareTargetAndPasteAnywhere()
    {
        var quickAdd = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "QuickAdd.razor");
        var addItem = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "AddItem.razor");
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var home = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Home.razor");
        var app = ReadComponent("OpenWish.Web", "Components", "App.razor");
        var script = ReadComponent("OpenWish.Web", "wwwroot", "app.js");
        var manifest = ReadComponent("OpenWish.Web", "wwwroot", "manifest.webmanifest");

        Assert.Contains("@page \"/add\"", quickAdd, StringComparison.Ordinal);
        Assert.Contains("@attribute [Authorize]", quickAdd, StringComparison.Ordinal);
        Assert.Contains("<label for=\"quick-add-text\" class=\"form-label\">Link or gift idea</label>", quickAdd, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"quick-add-help\"", quickAdd, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"choose-list-title\" aria-busy=\"@(_isLoading ? \"true\" : \"false\")\"", quickAdd, StringComparison.Ordinal);
        Assert.Contains("WishlistService.GetEditableWishlistsAsync(_userId)", quickAdd, StringComparison.Ordinal);
        Assert.DoesNotContain("CanUserEditWishlistByPublicIdAsync", quickAdd, StringComparison.Ordinal);
        Assert.Contains("NavigationManager.NavigateTo(GetAddItemHref(_wishlists[0]), replace: true);", quickAdd, StringComparison.Ordinal);
        Assert.Contains("ProductBookmarklet.Create(new Uri(NavigationManager.BaseUri))", quickAdd, StringComparison.Ordinal);
        Assert.Contains("@onclick:preventDefault=\"true\"", quickAdd, StringComparison.Ordinal);
        Assert.Contains("class=\"way-feedback\" role=\"status\"", quickAdd, StringComparison.Ordinal);

        Assert.Contains("[SupplyParameterFromQuery(Name = \"url\")]", addItem, StringComparison.Ordinal);
        Assert.Contains("capture.ApplyTo(_item);", addItem, StringComparison.Ordinal);
        Assert.Contains("InitialImportLink=\"@_initialImportLink\"", addItem, StringComparison.Ordinal);

        Assert.Contains("[JSInvokable]", details, StringComparison.Ordinal);
        Assert.Contains("if (!_canEdit || _itemModal is null || _itemModal.IsVisible || !ProductLink.ContainsWebAddress(text))", details, StringComparison.Ordinal);
        Assert.Contains("openWishListenForProductLinkPaste", details, StringComparison.Ordinal);
        Assert.Contains("_canEdit = await WishlistService.CanUserEditWishlistByPublicIdAsync(WishlistId, _currentUserId);", details, StringComparison.Ordinal);
        Assert.DoesNotContain("_wishlist.IsCollaborative;", details, StringComparison.Ordinal);
        Assert.Contains("openWishStopListeningForProductLinkPaste", details, StringComparison.Ordinal);
        Assert.Contains("Paste it anywhere on this page to add it.", details, StringComparison.Ordinal);

        Assert.Contains("openWishDialogs.size > 0", script, StringComparison.Ordinal);
        Assert.Contains("isEditableTarget(event.target)", script, StringComparison.Ordinal);
        Assert.Contains("closest(\"[data-product-link-input]\")", script, StringComparison.Ordinal);

        Assert.Contains("<label for=\"dashboard-quick-add\" class=\"quick-add-label\">", home, StringComparison.Ordinal);
        Assert.Contains("method=\"get\" action=\"/add\"", home, StringComparison.Ordinal);

        Assert.Contains("<link rel=\"manifest\"", app, StringComparison.Ordinal);
        Assert.Contains("href=\"@UiText.CurrentLanguage.ManifestPath\"", app, StringComparison.Ordinal);
        Assert.Contains("<link rel=\"apple-touch-icon\"", app, StringComparison.Ordinal);
        Assert.Contains("serviceWorker.register(\"service-worker.js\")", script, StringComparison.Ordinal);
        using var manifestJson = System.Text.Json.JsonDocument.Parse(manifest);
        var shareTarget = manifestJson.RootElement.GetProperty("share_target");
        Assert.Equal("./add", shareTarget.GetProperty("action").GetString());
        Assert.Equal("GET", shareTarget.GetProperty("method").GetString());
        Assert.Equal("url", shareTarget.GetProperty("params").GetProperty("url").GetString());
        Assert.Equal("text", shareTarget.GetProperty("params").GetProperty("text").GetString());
        Assert.Equal("title", shareTarget.GetProperty("params").GetProperty("title").GetString());
        Assert.Contains(
            manifestJson.RootElement.GetProperty("icons").EnumerateArray(),
            icon => icon.GetProperty("purpose").GetString() == "maskable");
    }

    [Fact]
    public void WishlistItemDialog_ProtectsSaveAndImportOperations()
    {
        var modalMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemModal.razor");
        var detailsMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var importerMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "ProductLinkImporter.razor");
        var importRules = ReadComponent("OpenWish.Shared", "Products", "ProductImport.cs");

        Assert.Contains("if (_isSubmitting || _isImporting || Model is null)", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@_isSubmitting\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@IsBusy\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("Saving changes...", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("IsSubmitting=\"@_isSubmitting\"", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\">@_saveError", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("if (saved)", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("ProductLink.TryParse(text, out var sharedLink)", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("if (_isImporting || Disabled || Model is null || _disposeCts.IsCancellationRequested)", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("The link is still here so you can try again.", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("Product import timed out", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("HttpStatusCode.TooManyRequests", importerMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("ImportUrl = string.Empty;", importerMarkup, StringComparison.Ordinal);
        Assert.Contains("The product link is ready", importRules, StringComparison.Ordinal);
        Assert.Contains("Your existing details were kept.", importRules, StringComparison.Ordinal);
        Assert.Contains("if (product is null)", importRules, StringComparison.Ordinal);
        Assert.Contains("Model.PublicId = Guid.NewGuid().ToString();", modalMarkup, StringComparison.Ordinal);
        Assert.Contains("_items[existingItemIndex] = savedItem;", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("_items.RemoveAt(existingItemIndex);", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("if (ShouldDisplayItem(savedItem))", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("else if (ShouldDisplayItem(savedItem))", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("WishlistService.AddItemToWishlistByPublicIdAsync(WishlistId, item)", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("savedItem.Comments = existingItem.Comments;", detailsMarkup, StringComparison.Ordinal);
        Assert.Contains("savedItem.Reservations = existingItem.Reservations;", detailsMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("await LoadItems();\n    }\n\n    private void HandleModalCancel", detailsMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventCards_UseExplicitNamedNavigationLinks()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventCard.razor");

        Assert.Contains("<h5 class=\"card-title\"><a class=\"event-card-link\" href=\"/events/@Event.PublicId\">@Event.Name</a></h5>", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("card-footer-row", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("@onclick=\"NavigateToEvent\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistCards_UseExplicitNamedNavigationLinks()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistCard.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistCard.razor.css");

        Assert.Contains("<h5 class=\"card-title\"><a class=\"wishlist-card-link\" href=\"/wishlists/@Wishlist.PublicId\">@Wishlist.Name</a></h5>", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("card-footer-row", markup, StringComparison.Ordinal);
        Assert.Contains("<p role=\"status\">Loading wishlist...</p>", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("@onclick=\"NavigateToWishlist\"", markup, StringComparison.Ordinal);
        var hoverStyles = styles[
            styles.IndexOf(".wishlist-card-link:hover", StringComparison.Ordinal)..styles.IndexOf(".wishlist-card-link::after", StringComparison.Ordinal)];
        Assert.Contains("color: var(--color-link);", hoverStyles, StringComparison.Ordinal);
        Assert.Contains("outline: 3px solid var(--color-link-hover);", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistCards_StretchNavigationWithoutCoveringOverflowActions()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistCard.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistCard.razor.css");

        Assert.Contains("class=\"dropdown d-inline-block wishlist-card-actions\"", markup, StringComparison.Ordinal);
        Assert.Contains(".wishlist-card-link::after {", styles, StringComparison.Ordinal);
        Assert.Contains("inset: 0;", styles, StringComparison.Ordinal);
        Assert.Contains("z-index: 1;", styles, StringComparison.Ordinal);
        var actionStyles = styles[
            styles.IndexOf(".wishlist-card-actions {", StringComparison.Ordinal)..styles.IndexOf(".wishlist-card:has(.kebab-menu", StringComparison.Ordinal)];
        Assert.Contains("position: relative;", actionStyles, StringComparison.Ordinal);
        Assert.Contains("z-index: 3;", actionStyles, StringComparison.Ordinal);
        Assert.Contains(".wishlist-card:has(.wishlist-card-link:focus-visible)", styles, StringComparison.Ordinal);
        Assert.Contains("await deleteDialog.ShowAsync(", markup, StringComparison.Ordinal);
        Assert.Contains("$\"dropdownMenu{wishlist.PublicId}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("overflow: hidden;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void EventCards_StretchNavigationWithoutCoveringOverflowActions()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventCard.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventCard.razor.css");

        Assert.Contains("class=\"dropdown d-inline-block event-card-actions\"", markup, StringComparison.Ordinal);
        Assert.Contains(".event-card-link::after {", styles, StringComparison.Ordinal);
        Assert.Contains("inset: 0;", styles, StringComparison.Ordinal);
        Assert.Contains("z-index: 1;", styles, StringComparison.Ordinal);
        Assert.Contains(".event-card-actions {", styles, StringComparison.Ordinal);
        Assert.Contains("z-index: 2;", styles, StringComparison.Ordinal);
        Assert.Contains(".event-card:focus-within", styles, StringComparison.Ordinal);
        Assert.Contains("min-height: 2.75rem;", styles, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-reduced-motion: reduce)", styles, StringComparison.Ordinal);
        Assert.DoesNotContain("overflow: hidden;", styles, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Wishlist", "WishlistCard")]
    [InlineData("Event", "EventCard")]
    public void CardOverflowActions_HaveExplicitHoverFocusAndOpenStates(string directory, string component)
    {
        var styles = ReadComponent("OpenWish.Web.Client", "Components", directory, $"{component}.razor.css");

        Assert.Contains(".kebab-menu:hover,", styles, StringComparison.Ordinal);
        Assert.Contains(".kebab-menu:focus-visible,", styles, StringComparison.Ordinal);
        Assert.Contains(".kebab-menu[aria-expanded=\"true\"] {", styles, StringComparison.Ordinal);
        Assert.Contains("background: var(--color-surface-hover);", styles, StringComparison.Ordinal);
        Assert.Contains("color: var(--color-text);", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void EventSectionLinks_SelectTheDestinationPanel()
    {
        var setup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "SecretSantaSetup.razor");
        foreach (var section in new[] { "event-invitations", "event-wishlists", "gift-exchange" })
        {
            Assert.Contains($"ActionHref=\"@($\"/events/{{Event.PublicId}}?section={section}\")\"", setup, StringComparison.Ordinal);
        }

        foreach (var component in new[] { "GiftExchangeDisplay", "EventReservedItems" })
        {
            var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", $"{component}.razor");
            Assert.Contains("href=\"@($\"/events/{EventId}?section=event-wishlists\")\"", markup, StringComparison.Ordinal);
        }

        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");
        Assert.Contains("id=\"event-wishlists\" hidden=\"@(ActiveSection != \"event-wishlists\")\"", details, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistManagement_LoadFailuresAreActionable()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "ManageWishlist.razor");

        Assert.Contains("Loading wishlist settings...", markup, StringComparison.Ordinal);
        Assert.Contains("_loadErrorMessage = \"We couldn't load this wishlist's settings. Try again.\"", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"LoadWishlistAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("Logger.LogError(ex, \"Failed to load wishlist management", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistAccessLoading_DistinguishesFailureFromAnEmptyList()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "ManageWishlist.razor");

        Assert.Contains("aria-busy=\"@(_loadingFriendsWithAccess || _loadingAvailableFriends || _sharingBusy ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("_friendsLoadErrorMessage = \"We couldn't load who can see this wishlist. Try again.\"", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RefreshFriendsWithAccessAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("_availableFriendsLoadErrorMessage = \"We couldn't load friends to share with. Try again.\"", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RefreshAvailableFriendsAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("await RefreshAvailableFriendsAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("_availableFriendsToShare.Clear();", markup, StringComparison.Ordinal);
        Assert.Contains("_friendsLoadErrorMessage is null &&", markup, StringComparison.Ordinal);
        Assert.True(
            markup.IndexOf("_friendsWithAccess = (await WishlistService.GetFriendsWithAccessByPublicIdAsync", StringComparison.Ordinal) <
            markup.IndexOf("private async Task RefreshAvailableFriendsAsync()", StringComparison.Ordinal));
        Assert.True(
            markup.IndexOf("_friendsLoadErrorMessage is not null", StringComparison.Ordinal) <
            markup.IndexOf("_friendsWithAccess.Count == 0", StringComparison.Ordinal));
    }

    [Fact]
    public void WishlistAccessActions_AreNamedAndDuplicateSafe()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "ManageWishlist.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "ManageWishlist.razor.css");

        Assert.Contains("aria-label=\"Remove access for @friendName\"", markup, StringComparison.Ordinal);
        Assert.Contains("<label class=\"form-label\" for=\"friend-access-select\">Friend to share with</label>", markup, StringComparison.Ordinal);
        Assert.Contains("<h2 class=\"h4\">Who can see this?</h2>", markup, StringComparison.Ordinal);
        Assert.Contains("<h2 class=\"h4\">Event connection</h2>", markup, StringComparison.Ordinal);
        Assert.Contains("if (string.IsNullOrEmpty(_selectedFriendToShareId) || _wishlist == null || _sharingBusy)", markup, StringComparison.Ordinal);
        Assert.Contains("if (string.IsNullOrEmpty(friendId) || _wishlist == null || _sharingBusy)", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Sharing...</span>", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("➕", markup, StringComparison.Ordinal);
        Assert.Contains("width: 44px;", styles, StringComparison.Ordinal);
        Assert.Contains("color: var(--color-link);", styles, StringComparison.Ordinal);
        Assert.Contains("color: var(--color-nav-icon);", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistEventConnections_DistinguishLoadingFailuresFromNoEvents()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "ManageWishlist.razor");

        Assert.Contains("aria-busy=\"@(_loadingEvents || _eventBusy ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("Loading event connections...", markup, StringComparison.Ordinal);
        Assert.Contains("_eventLoadErrorMessage = \"We couldn't load event connections. Try again.\"", markup, StringComparison.Ordinal);
        Assert.Contains("else if (_eventLoadErrorMessage is null && _availableEvents.Any())", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"event-connection-select\"", markup, StringComparison.Ordinal);
        Assert.Contains("if (_eventBusy)", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_eventErrorMessage = ex.Message", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventDeletionFailures_RemainVisibleAndRetryable()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventCard.razor");
        var indexMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "Index.razor");

        Assert.Contains("role=\"alert\"", markup, StringComparison.Ordinal);
        Assert.Contains("_deleteErrorMessage = $\"We couldn't delete", markup, StringComparison.Ordinal);
        Assert.Contains("Sign in again to delete this event.", markup, StringComparison.Ordinal);
        Assert.Contains("Event deleted, but the event list couldn't refresh.", markup, StringComparison.Ordinal);
        Assert.Contains("The deletion outcome couldn't be confirmed.", markup, StringComparison.Ordinal);
        Assert.Contains("IsMissingEvent(reconciliationException)", markup, StringComparison.Ordinal);
        Assert.Contains("else if (!_deleteCompleted)", markup, StringComparison.Ordinal);
        Assert.Contains("if (_deleteCompleted)", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_deleteCompleted = false;", markup, StringComparison.Ordinal);
        Assert.Contains("Logger.LogError(ex", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_currentUserId!", markup, StringComparison.Ordinal);
        Assert.Contains("@key=\"evt.PublicId\"", indexMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void PairingRuleLoading_DistinguishesFailureFromAnEmptyList()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeManager.razor");

        Assert.Contains("class=\"pairing-rules\" aria-busy=", markup, StringComparison.Ordinal);
        Assert.Contains("Loading pairing rules...", markup, StringComparison.Ordinal);
        Assert.Contains("We couldn't load pairing rules. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"LoadPairingRules\"", markup, StringComparison.Ordinal);
        Assert.Contains("Logger.LogError(ex, \"Failed to load pairing rules", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("// Ignore errors loading rules", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PairingRuleChanges_PreventDuplicatesAndAnnounceOutcomes()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeManager.razor");

        Assert.Contains("if (_updatingPairingRules)", markup, StringComparison.Ordinal);
        Assert.True(
            markup.Split("_updatingPairingRules ||", StringSplitOptions.None).Length >= 3,
            "Both pairing-direction paths should reject queued duplicate updates.");
        Assert.Contains("disabled=\"@_updatingPairingRules\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\" aria-live=\"polite\"", markup, StringComparison.Ordinal);
        Assert.Contains("Exclusion rule added.", markup, StringComparison.Ordinal);
        Assert.Contains("Exclusion rule removed.", markup, StringComparison.Ordinal);
        Assert.Contains("Your change was saved, but the rule list couldn't be refreshed.", markup, StringComparison.Ordinal);
        Assert.Contains("The change outcome couldn't be confirmed.", markup, StringComparison.Ordinal);
        Assert.Contains("ReconcilePairingRuleAddAsync(", markup, StringComparison.Ordinal);
        Assert.Contains("_updatingRuleAction == PairingRuleAction.Toggle", markup, StringComparison.Ordinal);
        Assert.Contains("_updatingRuleAction == PairingRuleAction.Remove", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Updating...</span>", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Removing...</span>", markup, StringComparison.Ordinal);
        Assert.Contains("The exclusion rule couldn't be updated. Try again.", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void GiftExchangeDrawAndReset_LogFailuresWithoutLeakingExceptions()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeManager.razor");

        Assert.Contains("if (Event?.PublicId == null || _drawing || _eventStateChanged)", markup, StringComparison.Ordinal);
        Assert.Contains("if (Event?.PublicId == null || _resetting || _eventStateChanged)", markup, StringComparison.Ordinal);
        Assert.Contains("Names couldn't be drawn. Check the participant list and try again.", markup, StringComparison.Ordinal);
        Assert.Contains("The gift exchange couldn't be reset. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("Names were drawn, but event details couldn't refresh.", markup, StringComparison.Ordinal);
        Assert.Contains("The gift exchange was reset, but event details couldn't refresh.", markup, StringComparison.Ordinal);
        Assert.Contains("ReconcileGiftExchangeStateAsync(", markup, StringComparison.Ordinal);
        Assert.Contains("ResetEventMutationState();", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(_drawing || _eventStateChanged)\"", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(_resetting || _eventStateChanged)\"", markup, StringComparison.Ordinal);
        Assert.True(
            markup.Split("disabled=\"@(_drawing || _eventStateChanged)\"", StringSplitOptions.None).Length >= 3,
            "Drawing and cancel controls should both preserve reload-only recovery.");
        Assert.True(
            markup.Split("disabled=\"@(_resetting || _eventStateChanged)\"", StringSplitOptions.None).Length >= 3,
            "Reset and cancel controls should both preserve reload-only recovery.");
        Assert.Contains("|| _eventStateChanged", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_drawErrorMessage = ex.Message", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_resetErrorMessage = ex.Message", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventDetails_ReloadsWhenInteractiveRoutingChangesTheEvent()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");

        Assert.Contains("protected override async Task OnParametersSetAsync()", markup, StringComparison.Ordinal);
        Assert.Contains("_loadedEventId", markup, StringComparison.Ordinal);
        Assert.Contains("loadVersion != _loadVersion", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventDetails_ExposeRecoverableLoadingFailures()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");

        Assert.Contains("Title=\"Event unavailable\"", markup, StringComparison.Ordinal);
        Assert.Contains("We couldn't load this event. Check your connection and try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RetryLoadAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@(_isLoading ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@_isLoading\"", markup, StringComparison.Ordinal);
        Assert.Contains("@(_isLoading ? \"Retrying...\" : \"Try again\")", markup, StringComparison.Ordinal);
        Assert.Contains("Logger.LogError(ex, \"Failed to load event {EventId}\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventManagement_ExposesRecoverableLoadingFailures()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "ManageEvent.razor");

        Assert.Contains("Title=\"Event management unavailable\"", markup, StringComparison.Ordinal);
        Assert.Contains("The event itself has not been changed.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RetryLoadAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("var loadVersion = ++_loadVersion;", markup, StringComparison.Ordinal);
        Assert.Contains("loadVersion != _loadVersion", markup, StringComparison.Ordinal);
        Assert.Contains("if (_isLoading)", markup, StringComparison.Ordinal);
        Assert.True(
            markup.IndexOf("NavigationManager.NavigateTo($\"/events/{eventId}\");", StringComparison.Ordinal) >
            markup.IndexOf("catch (Exception ex)", StringComparison.Ordinal));
        Assert.Contains("Logger.LogError(ex, \"Failed to load event management for {EventId}\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventManagement_PreventsDuplicateSavesAndKeepsFailuresOnTheForm()
    {
        var formMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventForm.razor");
        var managementMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "ManageEvent.razor");

        Assert.Contains("IsSubmitting=\"@_isSaving\"", managementMarkup, StringComparison.Ordinal);
        Assert.Contains("if (_event == null || _isSaving)", managementMarkup, StringComparison.Ordinal);
        Assert.Contains("var reloaded = await LoadEvent();", managementMarkup, StringComparison.Ordinal);
        Assert.Contains("Event changes saved.", managementMarkup, StringComparison.Ordinal);
        Assert.Contains("We couldn't save the event changes. Review the details and try again.", managementMarkup, StringComparison.Ordinal);
        Assert.Contains("\"Saving changes...\"", formMarkup, StringComparison.Ordinal);

        var controller = ReadComponent("OpenWish.Web", "Controllers", "EventController.cs");
        Assert.Contains("return Ok(updatedEvent);", controller, StringComparison.Ordinal);
    }

    [Fact]
    public void EventManagement_ConfirmsAndReconcilesParticipantRemoval()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "ManageEvent.razor");

        Assert.Contains("Title=\"Remove participant\"", markup, StringComparison.Ordinal);
        Assert.Contains("DescriptionId=\"remove-event-participant-description\"", markup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-initial-focus", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Removing...</span>", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Reloading event...</span>", markup, StringComparison.Ordinal);
        Assert.Contains("@if (_event?.IsGiftExchange == true)", markup, StringComparison.Ordinal);
        Assert.Contains("We couldn't confirm whether the participant was removed.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"ReloadParticipantRemovalAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("CanClose=\"@(!_isRemovingParticipant)\"", markup, StringComparison.Ordinal);
        Assert.Contains("<EventInvitations @key=\"_invitationsVersion\"", markup, StringComparison.Ordinal);
        Assert.True(
            markup.Split("_invitationsVersion++;", StringSplitOptions.None).Length >= 3,
            "Successful direct and reconciled removals should refresh invitation state.");

        var dialogMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "Dialog.razor");
        Assert.Contains("disabled=\"@(!CanClose)\"", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("return CanClose ? CloseAsync() : Task.CompletedTask;", dialogMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventParticipantSummaries_OmitEmailWhenItIsAlreadyTheDisplayName()
    {
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");
        var management = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "ManageEvent.razor");

        Assert.Contains("string.Equals(email, GetParticipantDisplayName(eventUser), StringComparison.OrdinalIgnoreCase)", details, StringComparison.Ordinal);
        Assert.Contains("string.Equals(email, GetOwnerDisplayName(), StringComparison.OrdinalIgnoreCase)", details, StringComparison.Ordinal);
        Assert.Contains("string.Equals(email, GetParticipantDisplayName(eventUser), StringComparison.OrdinalIgnoreCase)", management, StringComparison.Ordinal);
        Assert.Contains("string.Equals(email, GetOwnerDisplayName(), StringComparison.OrdinalIgnoreCase)", management, StringComparison.Ordinal);
    }

    [Fact]
    public void InvitationDecline_RequiresConfirmationAndUsesSafeErrors()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "AcceptInvite.razor");

        Assert.Contains("Title=\"Decline invitation\"", markup, StringComparison.Ordinal);
        Assert.Contains("DescriptionId=\"decline-invitation-description\"", markup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-initial-focus", markup, StringComparison.Ordinal);
        Assert.Contains("CanClose=\"@(!_isProcessing)\"", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Declining invitation...</span>", markup, StringComparison.Ordinal);
        Assert.Contains("The host will see that you declined", markup, StringComparison.Ordinal);
        Assert.Contains("We couldn't accept the invitation. Check your connection and try again.", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_errorMessage = ex.Message", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_rejectErrorMessage = ex.Message", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventInvitations_ExposeRecoverableLoadingAndBusyActionStates()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventInvitations.razor");

        Assert.Contains("class=\"card shadow-sm event-invitations\" aria-busy=", markup, StringComparison.Ordinal);
        Assert.Contains("We couldn't load event invitations. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("We couldn't load your friends. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@IsInvitationActionBusy\"", markup, StringComparison.Ordinal);
        Assert.Contains("RunInvitationActionAsync(", markup, StringComparison.Ordinal);
        Assert.Contains("Func<string, Task<bool>> operation", markup, StringComparison.Ordinal);
        Assert.Contains("if (!succeeded)", markup, StringComparison.Ordinal);
        Assert.True(
            markup.IndexOf("_inlineSuccessMessage = successMessage;", StringComparison.Ordinal) <
            markup.IndexOf("await LoadInvitations();", markup.IndexOf("_inlineSuccessMessage = successMessage;", StringComparison.Ordinal), StringComparison.Ordinal));
        Assert.Contains("role=\"status\" aria-live=\"polite\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_inlineErrorMessage = ex.Message", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ReservedItems_AnnounceRefreshesErrorsAndNewTabDestinations()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventReservedItems.razor");

        Assert.Contains("aria-busy=\"@_isLoading\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"reserved-items-status\"", markup, StringComparison.Ordinal);
        Assert.Contains("Reserved items refreshed.", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\">@_errorMessage", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Open @item.ItemName product in a new tab\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void FriendRequests_NameActionsAndAnnounceTheirOutcomes()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Social", "FriendRequestList.razor");

        Assert.Contains("aria-label=\"Accept friend request from @GetRequesterName(request)\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Decline friend request from @GetRequesterName(request)\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Resend friend request to @GetReceiverName(request)\"", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(!RendererInfo.IsInteractive || _processingRequestId is not null)\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\" aria-live=\"polite\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", markup, StringComparison.Ordinal);
        Assert.Contains("await OnFriendshipsChanged.InvokeAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("else if (!string.IsNullOrWhiteSpace(_loadErrorMessage))", markup, StringComparison.Ordinal);
        Assert.Contains("Friend requests could not be loaded. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RetryLoadRequests\"", markup, StringComparison.Ordinal);
        Assert.Contains("private async Task RetryLoadRequests()\n    {\n        if (_loading)", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(!RendererInfo.IsInteractive || _loading)\"", markup, StringComparison.Ordinal);
        Assert.Contains("string.IsNullOrWhiteSpace(_loadErrorMessage) && (_sentRequests.Any() || _pendingInvites.Any())", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Resend invitation to @invite.Email\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Cancel invitation to @invite.Email\"", markup, StringComparison.Ordinal);
        Assert.True(
            markup.IndexOf("var sentRequests = await", StringComparison.Ordinal) <
            markup.IndexOf("_receivedRequests = receivedRequests.ToList();", StringComparison.Ordinal));
    }

    [Fact]
    public void CommentDeletion_RequiresAFocusSafeConfirmation()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "ItemComments.razor");

        Assert.Contains("role=\"alertdialog\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"delete-comment-title-@comment.PublicId\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"delete-comment-description-@comment.PublicId\"", markup, StringComparison.Ordinal);
        Assert.Contains("@ref=\"_keepCommentButton\"", markup, StringComparison.Ordinal);
        Assert.Contains("await _keepCommentButton.FocusAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("openWishFocusElement\", elementId", markup, StringComparison.Ordinal);
        Assert.Contains("await _commentComposer.FocusAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("var removed = await WishlistService.RemoveItemCommentByPublicIdAsync", markup, StringComparison.Ordinal);
        Assert.Contains("await _errorAlert.FocusAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("Comment deleted.", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"commentText-@ItemPublicId\"", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"commentText-@ItemPublicId\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"commentText\"", markup, StringComparison.Ordinal);
        Assert.Contains("Comments could not be loaded. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RetryLoadComments\"", markup, StringComparison.Ordinal);
        Assert.Contains("private async Task<bool> LoadComments()", markup, StringComparison.Ordinal);
        Assert.Contains("private async Task RetryLoadComments()\n    {\n        if (_loading)", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(_loading || !RendererInfo.IsInteractive)\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ReservationCancellation_RequiresAFocusSafeConfirmation()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "ItemReservation.razor");
        var client = ReadComponent("OpenWish.Web.Client", "Services", "WishlistHttpClientService.cs");

        Assert.Contains("role=\"alertdialog\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"cancel-reservation-title-@ItemPublicId\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"cancel-reservation-description-@ItemPublicId\"", markup, StringComparison.Ordinal);
        Assert.Contains("@ref=\"_keepReservationButton\"", markup, StringComparison.Ordinal);
        Assert.Contains("await _keepReservationButton.FocusAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("await _cancelReservationButton.FocusAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("await _reserveItemButton.FocusAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("var canceled = await WishlistService.CancelReservationByPublicIdAsync", markup, StringComparison.Ordinal);
        Assert.Contains("await _errorAlert.FocusAsync();", markup, StringComparison.Ordinal);
        Assert.Contains("Reservation released.", markup, StringComparison.Ordinal);
        Assert.Contains("Sign in again to release this reservation.", markup, StringComparison.Ordinal);
        Assert.Contains("Reservation status could not be loaded. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RetryReservation\"", markup, StringComparison.Ordinal);
        Assert.Contains("else if (!string.IsNullOrWhiteSpace(_loadErrorMessage))", markup, StringComparison.Ordinal);
        Assert.Contains("private async Task RetryReservation()\n    {\n        if (_loading)", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(_loading || !RendererInfo.IsInteractive)\"", markup, StringComparison.Ordinal);
        Assert.Contains("PostAsJsonAsync($\"{BaseUrl}/{wishlistPublicId}/items/{itemId}/reserve\"", client, StringComparison.Ordinal);
        Assert.Contains("DeleteAsync($\"{BaseUrl}/{wishlistPublicId}/items/{itemId}/reservation\"", client, StringComparison.Ordinal);
        var reservationMethods = client[
            client.IndexOf("public async Task<bool> ReserveItemByPublicIdAsync", StringComparison.Ordinal)..client.IndexOf("public async Task<ItemReservationModel?> GetItemReservationByPublicIdAsync", StringComparison.Ordinal)];
        Assert.Equal(2, reservationMethods.Split(
            "return await response.Content.ReadFromJsonAsync<bool>();",
            StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void SharedDialog_ContainsFocusAndRestoresItToTheOpener()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "Dialog.razor");

        Assert.Contains("role=\"dialog\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-modal=\"true\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"@_titleId\"", markup, StringComparison.Ordinal);
        Assert.Contains("data-dialog-close", markup, StringComparison.Ordinal);
        Assert.Contains("openWishActivateDialog\", _dialogId, ReturnFocusElementId, true", markup, StringComparison.Ordinal);
        Assert.Contains("openWishDeactivateDialog\", _dialogId", markup, StringComparison.Ordinal);
        Assert.Contains("catch (JSDisconnectedException)", markup, StringComparison.Ordinal);
        Assert.True(
            markup.IndexOf("_isOpen = false;", StringComparison.Ordinal) <
            markup.IndexOf("openWishDeactivateDialog\", _dialogId", StringComparison.Ordinal));
        Assert.Contains("IAsyncDisposable", markup, StringComparison.Ordinal);

        var eventCardMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventCard.razor");
        var dialogScript = ReadComponent("OpenWish.Web", "wwwroot", "app.js");
        Assert.Contains("data-dialog-initial-focus", eventCardMarkup, StringComparison.Ordinal);
        Assert.Contains("ReturnFocusElementId=\"@($\"dropdownMenu{Event?.PublicId}\")\"", eventCardMarkup, StringComparison.Ordinal);
        Assert.Contains("await _cancelDeleteButton.FocusAsync();", eventCardMarkup, StringComparison.Ordinal);
        Assert.Contains("state.previouslyFocused?.isConnected", dialogScript, StringComparison.Ordinal);
        Assert.Contains("document.querySelector(\"main h1, main h2, main h3, main\")", dialogScript, StringComparison.Ordinal);
        Assert.Contains("new MutationObserver", dialogScript, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistVisibility_UsesNativeExclusiveChoices()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistForm.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistForm.razor.css");

        Assert.Equal(4, markup.Split(
            "type=\"radio\" name=\"wishlist-visibility\"",
            StringSplitOptions.None).Length - 1);
        Assert.Contains("checked=\"@(!Model.IsPrivate && !Model.IsFriendsOnly && !Model.IsPublicByLink)\"", markup, StringComparison.Ordinal);
        Assert.Contains("@onchange=\"@(() => SetVisibility(true, false))\"", markup, StringComparison.Ordinal);
        Assert.Contains("value=\"public-by-link\"", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(!Model.AllowGuestReservations)\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("role=\"radio\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("HandleVisibilityKeyDown", markup, StringComparison.Ordinal);
        Assert.Contains(".visibility-option:focus-within", styles, StringComparison.Ordinal);
        Assert.DoesNotContain(".visibility-option:has(", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistCreation_PreventsDuplicatesAndKeepsFailuresVisible()
    {
        var pageMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "NewWishlist.razor");
        var formMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistForm.razor");

        Assert.Contains("if (_isSubmitting)", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\">@_errorMessage", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("We couldn't create the wishlist.", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("await Task.Yield();", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@IsSubmitting\"", formMarkup, StringComparison.Ordinal);
        Assert.Contains("Creating wishlist...", formMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@IsSubmitting\"", formMarkup, StringComparison.Ordinal);

        var eventManagerMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventWishlistManager.razor");
        Assert.Contains("IsSubmitting=\"@_isSubmitting\"", eventManagerMarkup, StringComparison.Ordinal);
        Assert.Contains("var createdSuccessfully = false;", eventManagerMarkup, StringComparison.Ordinal);
        Assert.Contains("if (createdSuccessfully)", eventManagerMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void StandaloneItemCreation_PreventsDuplicatesAndKeepsFailuresVisible()
    {
        var pageMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "AddItem.razor");
        var formMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemForm.razor");

        Assert.Contains("if (_isSubmitting)", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\">@_errorMessage", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("We couldn't add this item.", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("await Task.Yield();", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("new() { PublicId = Guid.NewGuid().ToString() }", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(IsSubmitting || !RendererInfo.IsInteractive)\"", formMarkup, StringComparison.Ordinal);
        Assert.Contains("class=\"btn btn-outline-secondary\" disabled=\"@(IsSubmitting || !RendererInfo.IsInteractive)\"", formMarkup, StringComparison.Ordinal);
        var cancelHandler = pageMarkup[pageMarkup.IndexOf("private void HandleCancel()", StringComparison.Ordinal)..];
        Assert.Contains("if (_isSubmitting)", cancelHandler, StringComparison.Ordinal);
        Assert.True(
            cancelHandler.IndexOf("if (_isSubmitting)", StringComparison.Ordinal) <
            cancelHandler.IndexOf("NavigationManager.NavigateTo", StringComparison.Ordinal));
        Assert.Contains("Adding item...", formMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@(IsBusy ? \"true\" : \"false\")\"", formMarkup, StringComparison.Ordinal);
        Assert.Contains("type=\"submit\" class=\"btn btn-primary\" disabled=\"@(IsBusy || !RendererInfo.IsInteractive)\"", formMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("<EditForm Enhance", formMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void GiftExchangeDisplay_DistinguishesLoadingFailuresFromNoAssignment()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeDisplay.razor");

        Assert.Contains("aria-busy=\"@_loading\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-labelledby=\"gift-match-title\"", markup, StringComparison.Ordinal);
        Assert.Contains("Loading your match...", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", markup, StringComparison.Ordinal);
        Assert.Contains("We couldn't load your gift exchange match. Try again.", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"LoadGiftExchange\"", markup, StringComparison.Ordinal);
        Assert.Contains("Your assignment isn't available yet.", markup, StringComparison.Ordinal);
        Assert.Contains("Logger.LogError(ex", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventAndShoppingSurfaces_UseConsistentWordingAndCompactPhoneSummary()
    {
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");
        var reserved = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventReservedItems.razor");
        var manager = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventWishlistManager.razor");
        var lists = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");
        var planStyles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "GiftPlan", "Index.razor.css");

        Assert.Contains("?? \"No budget set\"", details, StringComparison.Ordinal);
        Assert.Contains("My reserved items", reserved, StringComparison.Ordinal);
        Assert.Contains("Not shared yet: @onlyWishlist.Name", manager, StringComparison.Ordinal);
        Assert.Contains("My wishlists", lists, StringComparison.Ordinal);
        Assert.Contains("Friends' wishlists", lists, StringComparison.Ordinal);
        Assert.Contains("grid-template-columns: repeat(2, minmax(0, 1fr));", planStyles, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere;", planStyles, StringComparison.Ordinal);
    }

    [Fact]
    public void GiftExchangeDisplay_ShowsTheNextStepAndDistinguishesMissingIdeas()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeDisplay.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeDisplay.razor.css");
        var page = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");

        Assert.Contains("You're shopping for", markup, StringComparison.Ordinal);
        Assert.Contains("<dt>Suggested budget</dt>", markup, StringComparison.Ordinal);
        Assert.Contains("<dt>Exchange date</dt>", markup, StringComparison.Ordinal);
        Assert.Contains("?? \"No budget set\"", markup, StringComparison.Ordinal);
        Assert.Contains("Checking shared gift ideas...", markup, StringComparison.Ordinal);
        Assert.Contains("!WishlistsLoaded", markup, StringComparison.Ordinal);
        Assert.Contains("_recipientWishlist != null && RecipientItemCount > 0", markup, StringComparison.Ordinal);
        Assert.Contains("RecipientWishlistUrl", markup, StringComparison.Ordinal);
        Assert.Contains("RecipientWishlistActionLabel", markup, StringComparison.Ordinal);
        Assert.Contains("?budget={budget.ToString(CultureInfo.InvariantCulture)}", markup, StringComparison.Ordinal);
        Assert.Contains("GiftBudget.IsValid(budget)", markup, StringComparison.Ordinal);
        Assert.Contains("UiText.Money(budget, _giftExchange.BudgetCurrency)", markup, StringComparison.Ordinal);
        Assert.True(
            markup.Split("href=\"@RecipientWishlistUrl\"", StringSplitOptions.None).Length >= 3,
            "Gift-match actions should preserve the budget for populated and empty recipient wishlists.");
        Assert.Contains("hasn't added gift ideas to their wishlist yet.", markup, StringComparison.Ordinal);
        Assert.Contains("hasn't shared a wishlist for this exchange yet.", markup, StringComparison.Ordinal);
        Assert.Contains("OrderByDescending(GetItemCount)", markup, StringComparison.Ordinal);
        Assert.Contains("Your match stays private.", markup, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere;", styles, StringComparison.Ordinal);
        Assert.Contains("min-height: 44px;", styles, StringComparison.Ordinal);
        Assert.Contains("ExchangeDate=\"@_event.Date\"", page, StringComparison.Ordinal);
        Assert.Contains("WishlistsLoaded=\"@_wishlistsLoaded\"", page, StringComparison.Ordinal);
        Assert.Contains("hidden=\"@(ActiveSection != \"match\")\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void MobileWishlistAddAction_IsInFlowAndVisiblyLabelled()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor.css");

        Assert.Contains("id=\"add-wishlist-item\"", markup, StringComparison.Ordinal);
        Assert.Contains("<span class=\"fab-label\">Add item</span>", markup, StringComparison.Ordinal);
        Assert.True(
            markup.IndexOf("id=\"add-wishlist-item\"", StringComparison.Ordinal) <
            markup.IndexOf("id=\"wishlist-items\"", StringComparison.Ordinal));
        Assert.Contains(".fab-label", styles, StringComparison.Ordinal);
        Assert.Contains("position: static;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistItemActions_HaveNamesAndMobileTouchTargets()
    {
        var pageMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");
        var pageStyles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor.css");
        var listMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemList.razor");
        var listStyles = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistItemList.razor.css");

        Assert.Contains("aria-label=\"Edit @item.Name\"", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Delete @item.Name\"", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-expanded=\"@(_expandedItemId == item.PublicId)\"", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"item-details-@item.PublicId\"", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("id=\"item-details-@item.PublicId\"", pageMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Edit @item.Name\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Delete @item.Name\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("min-width: 2.75rem;", pageStyles, StringComparison.Ordinal);
        Assert.Contains(".edit-actions .btn", listStyles, StringComparison.Ordinal);
        Assert.Contains("min-height: 2.75rem;", listStyles, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistFilterAndViewControls_HaveMobileTouchTargets()
    {
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor.css");

        Assert.Contains(".search-clear", styles, StringComparison.Ordinal);
        Assert.Contains(".view-toggle .btn", styles, StringComparison.Ordinal);
        Assert.Contains(".filter-chip", styles, StringComparison.Ordinal);
        Assert.Contains(".sort-option", styles, StringComparison.Ordinal);
        Assert.Contains("min-height: 2.75rem;", styles, StringComparison.Ordinal);
        Assert.Contains("flex: 1;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void SecretSantaSetupActions_HaveMobileTouchTargets()
    {
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Event", "SetupStep.razor.css");

        Assert.Contains(".setup-step .btn", styles, StringComparison.Ordinal);
        Assert.Contains("min-height: 2.75rem;", styles, StringComparison.Ordinal);
        Assert.Contains("grid-column: 1 / -1;", styles, StringComparison.Ordinal);
        Assert.Contains("width: 100%;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void InlineConfirmations_HaveMobileTouchTargets()
    {
        var commentStyles = ReadComponent(
            "OpenWish.Web.Client", "Components", "Wishlist", "ItemComments.razor.css");
        var reservationStyles = ReadComponent(
            "OpenWish.Web.Client", "Components", "Wishlist", "ItemReservation.razor.css");

        Assert.Contains(".item-comments .btn", commentStyles, StringComparison.Ordinal);
        Assert.Contains("min-width: 2.75rem;", commentStyles, StringComparison.Ordinal);
        Assert.Contains("min-height: 2.75rem;", commentStyles, StringComparison.Ordinal);
        Assert.Contains(".item-reservation .btn", reservationStyles, StringComparison.Ordinal);
        Assert.Contains("min-height: 2.75rem;", reservationStyles, StringComparison.Ordinal);
    }

    [Fact]
    public void PersonalWishlistFailures_DoNotAppearAsEmptyResults()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");

        Assert.Contains("aria-busy=\"@(_loadingWishlists ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("else if (_loadingWishlists)", markup, StringComparison.Ordinal);
        Assert.Contains("if (firstRender && _loadingWishlists)", markup, StringComparison.Ordinal);
        Assert.Contains("@if (!string.IsNullOrWhiteSpace(_wishlistLoadError))", markup, StringComparison.Ordinal);
        Assert.Contains("Your wishlists could not be loaded. Refresh the page to try again.", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void FriendsWishlistFailures_DoNotAppearAsEmptyResults()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "Index.razor");

        Assert.Contains("aria-busy=\"@(loadingFriendsWishlists ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("else if (!string.IsNullOrWhiteSpace(_friendsWishlistLoadError))", markup, StringComparison.Ordinal);
        Assert.Contains("Friends' wishlists could not be loaded. Refresh the page to try again.", markup, StringComparison.Ordinal);
        Assert.Contains("Sign in again to load friends' wishlists.", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void FriendInvitations_PreventDuplicateSubmissionsAndExposeBusyState()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Social", "FriendSearch.razor");

        Assert.Contains("aria-busy=\"@(_sendingInvites ? \"true\" : \"false\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("if (_sendingInvites)", markup, StringComparison.Ordinal);
        Assert.Contains("type=\"button\" @onclick=\"SendEmailInvites\"", markup, StringComparison.Ordinal);
        Assert.Contains("Sign in again to send friend invitations.", markup, StringComparison.Ordinal);
        Assert.Contains(
            "catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)",
            markup,
            StringComparison.Ordinal);
        Assert.Contains("Logger.LogError(ex, \"Failed to send friend invitations.\")", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void FriendList_ProvidesRecoverableNamedActionsAndFeedback()
    {
        var listMarkup = ReadComponent("OpenWish.Web.Client", "Components", "Social", "FriendList.razor");
        var dialogMarkup = ReadComponent(
            "OpenWish.Web.Client", "Components", "Social", "FriendRemoveConfirmationDialog.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Social", "FriendList.razor.css");

        Assert.Contains("aria-busy=\"@(_loading ? \"true\" : \"false\")\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"RetryLoadFriends\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Remove @GetFriendName(friend) from friends\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\" aria-live=\"polite\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("DescriptionId=\"friend-removal-description\"", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("Keep friend", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("Remove friend", dialogMarkup, StringComparison.Ordinal);
        Assert.Contains("if (_isRemoving)", dialogMarkup, StringComparison.Ordinal);
        Assert.Equal(2, dialogMarkup.Split("disabled=\"@_isRemoving\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("Wishlists shared directly may remain available.", listMarkup, StringComparison.Ordinal);
        Assert.True(
            listMarkup.IndexOf("_statusMessage = $\"{friendName} removed", StringComparison.Ordinal) <
            listMarkup.IndexOf(
                "await LoadFriends(silent: true);",
                listMarkup.IndexOf("private async Task ConfirmRemoveFriend", StringComparison.Ordinal),
                StringComparison.Ordinal));
        Assert.Contains("min-height: 2.75rem;", styles, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"View wishlists shared by @GetFriendName(friend)\"", listMarkup, StringComparison.Ordinal);
        Assert.Contains("/wishlists?tab=friends&owner=", listMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void Dashboard_ExposesPersonalizedContentLoadingState()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Home.razor");

        Assert.Contains("@attribute [StreamRendering]", markup, StringComparison.Ordinal);
        Assert.Contains(
            "class=\"dashboard-content\" aria-busy=\"@(_isLoading ? \"true\" : \"false\")\"",
            markup,
            StringComparison.Ordinal);
        Assert.Contains("Loading your dashboard...", markup, StringComparison.Ordinal);
        Assert.Contains("else", markup, StringComparison.Ordinal);
        Assert.Contains("finally", markup, StringComparison.Ordinal);
        Assert.Contains("_isLoading = false;", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Dashboard_ReservesFullWelcomeForFirstRunAndKeepsReturningHeaderCompact()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Home.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Home.razor.css");

        Assert.Contains("DashboardWelcome.Create(", markup, StringComparison.Ordinal);
        Assert.Contains("[PersistentState]\n    public DashboardWelcome? Welcome { get; set; }", markup.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("@if (Welcome is null)", markup, StringComparison.Ordinal);
        Assert.Contains("else if (Welcome.IsFirstRun)", markup, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"visually-hidden\">Your dashboard</h1>", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"dashboard-hero dashboard-welcome\" data-welcome=\"@Welcome.Kind\"", markup, StringComparison.Ordinal);
        Assert.Contains("<h1>@Welcome.Headline</h1>", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Welcome Back!", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Friend Requests", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Upcoming Events", markup, StringComparison.Ordinal);

        Assert.Contains("min-height: 2.75rem;", styles, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-reduced-motion: reduce)", styles, StringComparison.Ordinal);
        Assert.Contains("grid-column: 1 / -1;", styles, StringComparison.Ordinal);
        var normalizedStyles = styles.ReplaceLineEndings("\n");
        Assert.Contains(".dashboard-hero-copy > p:not(.welcome-note) {\n    max-width: 38rem;\n    margin: 0;\n    overflow-wrap: anywhere;", normalizedStyles, StringComparison.Ordinal);
        Assert.Contains(".dashboard-welcome-copy {\n    position: relative;\n    z-index: 1;\n    min-width: 0;\n    overflow-wrap: anywhere;", normalizedStyles, StringComparison.Ordinal);
    }

    [Fact]
    public void AccountNavigation_IsLabelledAndResponsive()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Shared", "ManageNavMenu.razor");
        var navigation = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "PageSections.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "PageSections.razor.css");

        Assert.Contains("<PageSections Label=\"Account settings\"", markup, StringComparison.Ordinal);
        Assert.Contains("<nav aria-label=\"@Label\"", navigation, StringComparison.Ordinal);
        Assert.Contains("aria-current=", navigation, StringComparison.Ordinal);
        Assert.Contains("min-height: 44px;", styles, StringComparison.Ordinal);
        Assert.Contains("flex-wrap: wrap;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void Profile_ExplainsReadOnlyAndOptionalFields()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "Index.razor");

        Assert.Contains("aria-describedby=\"username-help\" readonly", markup, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"tel\" inputmode=\"tel\" aria-describedby=\"phone-help\"", markup, StringComparison.Ordinal);
        Assert.Contains("cannot be edited from your profile", markup, StringComparison.Ordinal);
        Assert.Contains("not shown on wishlists or events", markup, StringComparison.Ordinal);
        Assert.Contains(">Save profile</button>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EmailSettings_ExposeConfirmationStatusAndChangeGuidance()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "Email.razor");

        Assert.Contains("aria-describedby=\"email-status\" readonly", markup, StringComparison.Ordinal);
        Assert.Contains("<span>Confirmed</span>", markup, StringComparison.Ordinal);
        Assert.Contains("Confirmation needed", markup, StringComparison.Ordinal);
        Assert.Contains("Send confirmation email", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"new-email-help\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordSettings_ConnectPasswordRequirements()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "ChangePassword.razor");
        var setPasswordMarkup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "SetPassword.razor");

        Assert.Contains("id=\"password-guidance\"", markup, StringComparison.Ordinal);
        Assert.Contains("6 to 100 characters", markup, StringComparison.Ordinal);
        Assert.Contains("uppercase letter, lowercase letter, number, and symbol", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"password-guidance\"", markup, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"current-password\"", markup, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"new-password\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"password-guidance\"", setPasswordMarkup, StringComparison.Ordinal);
        Assert.Contains("6 to 100 characters", setPasswordMarkup, StringComparison.Ordinal);
        Assert.Contains("uppercase letter, lowercase letter, number, and symbol", setPasswordMarkup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"password-guidance\"", setPasswordMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void PersonalDataActions_NameTheirOutcomeAndKeepDeletionReversible()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "PersonalData.razor");
        var deletionMarkup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "DeletePersonalData.razor");

        Assert.Contains("Download personal data", markup, StringComparison.Ordinal);
        Assert.Contains("Review account deletion", markup, StringComparison.Ordinal);
        Assert.Contains("cannot be undone", markup, StringComparison.Ordinal);
        Assert.Contains("Keep my account", deletionMarkup, StringComparison.Ordinal);
        Assert.Contains("Delete my account", deletionMarkup, StringComparison.Ordinal);
        Assert.Contains("d-flex flex-column flex-sm-row gap-2", deletionMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("flex-column-reverse", deletionMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoFactorSettings_ExposeStatusAndPrioritizeTheNextAction()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "TwoFactorAuthentication.razor");

        Assert.Contains("Two-factor authentication is on.", markup, StringComparison.Ordinal);
        Assert.Contains("Two-factor authentication is off.", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", markup, StringComparison.Ordinal);
        Assert.Contains(">Set up authenticator app</a>", markup, StringComparison.Ordinal);
        Assert.Contains("An authenticator key is available.", markup, StringComparison.Ordinal);
        Assert.Contains(">Verify authenticator code</a>", markup, StringComparison.Ordinal);
        Assert.Contains("Your authenticator app is connected.", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Finish authenticator setup", markup, StringComparison.Ordinal);
        Assert.Contains(">Replace recovery codes</a>", markup, StringComparison.Ordinal);
        Assert.Contains(">Turn off 2FA</a>", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("generate a new set of recovery codes", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void AuthenticatorSetup_ProvidesAUsableManualKeyAndCodeInput()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "EnableAuthenticator.razor");

        Assert.Contains("id=\"shared-key\"", markup, StringComparison.Ordinal);
        Assert.Contains("supports time-based one-time passwords (TOTP)", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Scan the QR Code", markup, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"one-time-code\" inputmode=\"numeric\" maxlength=\"11\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"verification-code-help\"", markup, StringComparison.Ordinal);
        Assert.Contains(">Verify and enable 2FA</button>", markup, StringComparison.Ordinal);
        Assert.Contains("InputModel : IValidatableObject", markup, StringComparison.Ordinal);
        Assert.Contains("normalizedCode.Length != 6", markup, StringComparison.Ordinal);
        Assert.Contains("character is < '0' or > '9'", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void RecoveryCodeReplacement_ExplainsInvalidationAndOffersSafeExit()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "GenerateRecoveryCodes.razor");
        var codesMarkup = ReadComponent("OpenWish.Web", "Components", "Account", "Shared", "ShowRecoveryCodes.razor");

        Assert.Contains("current recovery codes will stop working immediately", markup, StringComparison.Ordinal);
        Assert.Contains(">Keep current recovery codes</a>", markup, StringComparison.Ordinal);
        Assert.Contains(">Replace recovery codes</button>", markup, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Recovery codes\"", codesMarkup, StringComparison.Ordinal);
        Assert.Contains("They will not be shown again.", codesMarkup, StringComparison.Ordinal);
        Assert.Contains(">Done saving codes</a>", codesMarkup, StringComparison.Ordinal);
    }

    [Fact]
    public void AuthenticatorReset_ExplainsImpactAndOffersSafeExit()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "ResetAuthenticator.razor");

        Assert.Contains("current authenticator codes will stop working immediately", markup, StringComparison.Ordinal);
        Assert.Contains("<PageTitle>Reset authenticator app</PageTitle>", markup, StringComparison.Ordinal);
        Assert.Contains("will turn off until you connect and verify the new key", markup, StringComparison.Ordinal);
        Assert.Contains(">Keep current authenticator</a>", markup, StringComparison.Ordinal);
        Assert.Contains(">Reset authenticator app</button>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void DisableTwoFactor_ExplainsReducedProtectionAndOffersSafeExit()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Manage", "Disable2fa.razor");

        Assert.Contains("rely on your password alone", markup, StringComparison.Ordinal);
        Assert.Contains("existing authenticator key will remain available", markup, StringComparison.Ordinal);
        Assert.Contains(">Keep 2FA on</a>", markup, StringComparison.Ordinal);
        Assert.Contains(">Turn off 2FA</button>", markup, StringComparison.Ordinal);
        Assert.Contains("Two-factor authentication is off.", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Login_ExplainsPersistentSessionsAndGroupsRecoveryActions()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Login.razor");

        Assert.Contains("id=\"remember-me\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"remember-me-help\"", markup, StringComparison.Ordinal);
        Assert.Contains("Avoid this on shared devices.", markup, StringComparison.Ordinal);
        Assert.Contains("<h3 class=\"h6\">Need help signing in?</h3>", markup, StringComparison.Ordinal);
        Assert.Contains(">Reset your password</a>", markup, StringComparison.Ordinal);
        Assert.Contains(">Resend your confirmation email</a>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Registration_ConnectsPasswordRequirementsAndSignInAction()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Register.razor");

        Assert.Contains("id=\"password-guidance\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"password-guidance\"", markup, StringComparison.Ordinal);
        Assert.Contains("6 to 100 characters", markup, StringComparison.Ordinal);
        Assert.Contains("uppercase letter, lowercase letter, number, and symbol", markup, StringComparison.Ordinal);
        Assert.Contains(">Create account</button>", markup, StringComparison.Ordinal);
        Assert.Contains("GetUriWithQueryParameters(\"Account/Login\"", markup, StringComparison.Ordinal);
        Assert.Contains(">Sign in</a>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstMatchOpening_IsOptionalSemanticAndReducedMotionSafe()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeDisplay.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Event", "GiftExchangeDisplay.razor.css");
        var form = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventForm.razor");
        Assert.Contains("UseGiftBoxReveal && _giftExchange?.MatchOpenedOn is null", markup, StringComparison.Ordinal);
        Assert.Contains("type=\"button\" class=\"gift-box-button\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"gift-box-help\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-hidden=\"true\"", markup, StringComparison.Ordinal);
        Assert.Contains("ElementId=\"revealed-match-name\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", markup, StringComparison.Ordinal);
        Assert.Contains("prefers-reduced-motion: reduce", styles, StringComparison.Ordinal);
        Assert.Contains("animation: none", styles, StringComparison.Ordinal);
        Assert.Contains("for=\"gift-box-reveal\"", form, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"gift-box-reveal-help\"", form, StringComparison.Ordinal);
    }

    [Fact]
    public void Registration_KeepsLabelsVisibleAndPasswordToggleProgressive()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Register.razor");
        Assert.DoesNotContain("form-floating", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"Input.Email\"", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"Input.Password\"", markup, StringComparison.Ordinal);
        Assert.Contains("for=\"Input.ConfirmPassword\"", markup, StringComparison.Ordinal);
        Assert.Contains("hidden data-password-toggle", markup, StringComparison.Ordinal);
        Assert.Contains("aria-controls=\"Input.Password Input.ConfirmPassword\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"false\"", markup, StringComparison.Ordinal);
        Assert.Contains("nameof(ValidationText.ConfirmPassword)", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordRecovery_ExplainsPrivateOutcomeAndProvidesSafeNavigation()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "ForgotPassword.razor");

        Assert.Contains("class=\"auth-page auth-page-compact\"", markup, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"email\" inputmode=\"email\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"reset-email-help\"", markup, StringComparison.Ordinal);
        Assert.Contains("If an eligible account matches", markup, StringComparison.Ordinal);
        Assert.Contains(">Send reset link</button>", markup, StringComparison.Ordinal);
        Assert.Contains("href=\"Account/Login\"><OpenWishIcon Name=\"arrow-left\" />Back to sign in</a>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordReset_ConnectsRequirementsAndNamesItsOutcome()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "ResetPassword.razor");

        Assert.Contains("class=\"auth-page auth-page-compact\"", markup, StringComparison.Ordinal);
        Assert.Contains("id=\"password-guidance\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"password-guidance\"", markup, StringComparison.Ordinal);
        Assert.Contains("6 to 100 characters", markup, StringComparison.Ordinal);
        Assert.Contains("uppercase letter, lowercase letter, number, and symbol", markup, StringComparison.Ordinal);
        Assert.Contains(">Save new password</button>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfirmationEmailRecovery_UsesEmailSemanticsAndPrivacyGuidance()
    {
        var markup = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "ResendEmailConfirmation.razor");

        Assert.Contains("class=\"auth-page auth-page-compact\"", markup, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"email\" inputmode=\"email\"", markup, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"confirmation-email-help\"", markup, StringComparison.Ordinal);
        Assert.Contains("For privacy, the result is the same", markup, StringComparison.Ordinal);
        Assert.Contains(">Send confirmation email</button>", markup, StringComparison.Ordinal);
        Assert.Contains("Back to sign in</a>", markup, StringComparison.Ordinal);
        Assert.Contains("[\"returnUrl\"] = ReturnUrl", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseNotes_LoadFailuresOfferADuplicateSafeRetry()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "WhatsNew.razor");

        Assert.Contains("disabled=\"@(_isLoading || !RendererInfo.IsInteractive)\"", markup, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"LoadReleaseNotesAsync\"", markup, StringComparison.Ordinal);
        Assert.Contains("@(_isLoading ? \"Trying again...\" : \"Try again\")", markup, StringComparison.Ordinal);
        Assert.Contains("if (_isLoading)", markup, StringComparison.Ordinal);
        Assert.True(
            markup.IndexOf("_releases = (await", StringComparison.Ordinal) <
            markup.IndexOf("_loadError = null;", StringComparison.Ordinal));
    }

    [Fact]
    public void ThemeToggle_OffersLightDarkAndSystemAsOneRadioGroup()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "ThemeToggle.razor");
        var code = ReadComponent("OpenWish.Web.Client", "Components", "Shared", "ThemeToggle.razor.cs");
        var script = ReadComponent("OpenWish.Web", "wwwroot", "theme.js");

        Assert.Contains("role=\"radiogroup\" aria-label=\"Theme\"", markup, StringComparison.Ordinal);
        Assert.Contains("type=\"radio\" name=\"openwish-theme\"", markup, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(!RendererInfo.IsInteractive)\"", markup, StringComparison.Ordinal);
        Assert.Contains("(\"light\", \"sun\", \"Light\")", code, StringComparison.Ordinal);
        Assert.Contains("(\"dark\", \"moon-stars\", \"Dark\")", code, StringComparison.Ordinal);
        Assert.Contains("(\"system\", \"circle-half\", \"System\")", code, StringComparison.Ordinal);
        Assert.Contains("return preferences.indexOf(stored) >= 0 ? stored : 'system';", script, StringComparison.Ordinal);
        Assert.Contains("if (getPreference() === 'system' && applyResolved(resolve('system'))) notify();", script, StringComparison.Ordinal);
    }

    [Fact]
    public void EventCreation_NamesBothSupportedPlanningWorkflows()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "NewEvent.razor");

        Assert.Contains("<PageTitle>Create an event</PageTitle>", markup, StringComparison.Ordinal);
        Assert.Contains("Title=\"Create an event\"", markup, StringComparison.Ordinal);
        Assert.Contains("gift exchange or coordinate wishlists for a celebration", markup, StringComparison.Ordinal);
        Assert.Contains("class=\"btn btn-outline-secondary page-header-back\" href=\"/events\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void StandaloneItemCreation_ProvidesFirstIdeaContextAndSafeNavigation()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "AddItem.razor");

        Assert.Contains("FirstIdea ? \"Add your first idea\" : \"Add an item\"", markup, StringComparison.Ordinal);
        Assert.Contains("Your wishlist is ready. Add an idea to get it started.", markup, StringComparison.Ordinal);
        Assert.Contains("[SupplyParameterFromQuery(Name = \"firstIdea\")] public bool FirstIdea", markup, StringComparison.Ordinal);
        Assert.Contains("href=\"/wishlists/@WishlistId\"", markup, StringComparison.Ordinal);
        Assert.Contains("OnCancel=\"@HandleCancel\"", markup, StringComparison.Ordinal);
        Assert.Contains("NavigationManager.NavigateTo($\"/wishlists/{WishlistId}\")", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WishlistCreation_UsesTheStandardPageContext()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "NewWishlist.razor");

        Assert.Contains("<PageTitle>Create a wishlist</PageTitle>", markup, StringComparison.Ordinal);
        Assert.Contains("Title=\"Create a wishlist\"", markup, StringComparison.Ordinal);
        Assert.Contains("keep it private to start", markup, StringComparison.Ordinal);
        Assert.Contains("new() { Name = \"\", IsPrivate = true }", markup, StringComparison.Ordinal);
        Assert.Contains("items/new?firstIdea=true", markup, StringComparison.Ordinal);
        Assert.Contains("Back to wishlists", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptInvite_ShowsAFormattedHostAndMatchingWording()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "AcceptInvite.razor");

        Assert.Contains("Hosted by @HostName", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("@_event.CreatedBy?.UserName ??", markup, StringComparison.Ordinal);
        Assert.Contains("AcceptedMessage", markup, StringComparison.Ordinal);
        Assert.Contains("You're part of this event.", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void NewEvent_HasNoFakeStepCounterAndLinksBackToEvents()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "NewEvent.razor");

        Assert.DoesNotContain("Step 1 of 3", markup, StringComparison.Ordinal);
        Assert.Contains("<a class=\"btn btn-outline-secondary page-header-back\" href=\"/events\">", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventDetails_ParticipantGuidanceReflectsSharedWishlistAndNeverDeadEnds()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");

        Assert.Contains("data-testid=\"participant-wishlist-shared\"", markup, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"participant-add-wishlist\"", markup, StringComparison.Ordinal);
        Assert.Contains("_isAcceptedParticipant && !_isOwner", markup, StringComparison.Ordinal);
        Assert.Contains("href=\"/events\">Open my invitations</a>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptInvite_ShowsOneOutcomeMessageAndNeverDeadEnds()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "AcceptInvite.razor");

        Assert.Equal(2, markup.Split("data-testid=\"invitation-outcome\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("@(_successMessage ?? AcceptedMessage)", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Logged in as", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("_errorMessage = \"We couldn't find a matching invitation.\"", markup, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"invitation-switch-account\"", markup, StringComparison.Ordinal);
        Assert.Contains("Accepting invitation...", markup, StringComparison.Ordinal);
        Assert.Contains("aria-busy=\"@_isProcessing\"", markup, StringComparison.Ordinal);
        Assert.Contains("_continueLink.FocusAsync()", markup, StringComparison.Ordinal);
        Assert.Contains("<a class=\"btn btn-outline-secondary\" href=\"/events\">Back to events</a>", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventDetails_RemindsDrawnParticipantsWithoutAWishlistToShareOne()
    {
        var markup = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");

        Assert.Contains("data-testid=\"participant-add-wishlist-after-draw\"", markup, StringComparison.Ordinal);
        Assert.Contains("_isAcceptedParticipant && !_isOwner && _event.IsGiftExchange && _wishlistsLoaded && !HasSharedGiftIdeas", markup, StringComparison.Ordinal);
        Assert.Contains("Help your gift giver choose something you'll love.", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("gift giver can't see any ideas", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void EventWishlistCreation_OnlyShowsApplicableSharingChoices()
    {
        var form = ReadComponent("OpenWish.Web.Client", "Components", "Wishlist", "WishlistForm.razor");
        var manager = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventWishlistManager.razor");
        Assert.Contains("@if (IsEventWishlist)", form, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"event-wishlist-sharing\"", form, StringComparison.Ordinal);
        Assert.Contains("<fieldset disabled=\"@IsSubmitting\">", form, StringComparison.Ordinal);
        Assert.Contains("IsEventWishlist=\"true\"", manager, StringComparison.Ordinal);
        Assert.Contains("AutoFocusName=\"true\"", manager, StringComparison.Ordinal);
        Assert.Contains("Add my first gift idea", manager, StringComparison.Ordinal);
        Assert.Contains("Name = \"My gift ideas\"", manager, StringComparison.Ordinal);
        Assert.Contains("IsFriendsOnly = true", manager, StringComparison.Ordinal);
        Assert.Contains("IsCollaborative = false", manager, StringComparison.Ordinal);
    }

    [Fact]
    public void EventWishlistSharing_PreservesVisibleActionNameAndWrapsLongParticipantText()
    {
        var manager = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventWishlistManager.razor");
        var styles = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventWishlistManager.razor.css");

        Assert.Contains("aria-label=\"@GetShareWishlistAccessibleName(onlyWishlist)\"", manager, StringComparison.Ordinal);
        Assert.Contains("<span>@GetShareWishlistButtonText()</span>", manager, StringComparison.Ordinal);
        Assert.Contains("private string GetShareWishlistButtonText() => _isSubmitting ? \"Sharing wishlist...\" : \"Share wishlist\";", manager, StringComparison.Ordinal);
        Assert.Contains("$\"{GetShareWishlistButtonText()} {wishlist.Name}\"", manager, StringComparison.Ordinal);
        Assert.Contains(".event-wishlist-manager .event-participant-row {", styles, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere;", styles, StringComparison.Ordinal);
        Assert.Contains(".event-wishlist-manager .event-participant-wishlist .event-wishlist-summary {", styles, StringComparison.Ordinal);
        Assert.Contains("min-width: 0;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void ExchangeReadiness_WaitsForLoadedGiftIdeas()
    {
        var setup = ReadComponent("OpenWish.Web.Client", "Components", "Event", "SecretSantaSetup.razor");
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");
        Assert.Contains("WishlistsLoaded && Event.EventWishlists.Any", setup, StringComparison.Ordinal);
        Assert.Contains("Checking shared gift ideas...", setup, StringComparison.Ordinal);
        Assert.Contains("WishlistsLoaded=\"@_wishlistsLoaded\"", details, StringComparison.Ordinal);
        Assert.Contains("else if (HasSharedGiftIdeas)", details, StringComparison.Ordinal);
        Assert.Contains("Add gift ideas</a>", details, StringComparison.Ordinal);
    }

    [Fact]
    public void EventInvitations_AreInlineWithProgressAndOrganizerAcceptance()
    {
        var invitations = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventInvitations.razor");
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "EventDetails.razor");

        Assert.DoesNotContain("_showInviteModal", invitations, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"invite-progress\"", invitations, StringComparison.Ordinal);
        Assert.Contains("role=\"progressbar\" aria-label=\"Invitations sent\"", invitations, StringComparison.Ordinal);
        Assert.Contains("aria-valuemax=\"@_sendTotal\" aria-valuenow=\"@_sendCompleted\"", invitations, StringComparison.Ordinal);
        Assert.Contains("IsOwner && !NamesDrawn && HasStatus(invitation, \"Pending\")", invitations, StringComparison.Ordinal);
        Assert.Contains("Title=\"Mark as accepted\"", invitations, StringComparison.Ordinal);
        Assert.Contains("for=\"mark-accepted-name\"", invitations, StringComparison.Ordinal);
        Assert.Contains("public async Task FocusComposerAsync()", invitations, StringComparison.Ordinal);

        Assert.Contains("@if (_isOwner && HasEventElapsed)", details, StringComparison.Ordinal);
        Assert.Contains("EventCountdown.IsPast(_event.Date, DateTimeOffset.UtcNow)", details, StringComparison.Ordinal);
        Assert.Contains("OnInviteRequested=\"FocusInvitationComposer\"", details, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedWishlist_ShowsItsOwnerWithoutExposingAnEmail()
    {
        var details = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Wishlists", "WishlistDetails.razor");

        Assert.Contains("data-testid=\"wishlist-owner\"", details, StringComparison.Ordinal);
        Assert.Contains("_isOwner || _wishlist?.Owner is not { } owner", details, StringComparison.Ordinal);
        Assert.Contains("PublicDisplayName.ForGiftRecipient(owner.UserName, null)", details, StringComparison.Ordinal);
    }

    [Fact]
    public void Invitees_ChooseBetweenAnAccountAndNoAccount()
    {
        var form = ReadComponent("OpenWish.Web.Client", "Components", "Event", "EventForm.razor");
        var join = ReadComponent("OpenWish.Web.Client", "Components", "Pages", "Events", "AcceptInvite.razor");
        var register = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Register.razor");
        var login = ReadComponent("OpenWish.Web", "Components", "Account", "Pages", "Login.razor");
        var script = ReadComponent("OpenWish.Web", "wwwroot", "app.js");

        Assert.DoesNotContain("allow-guest-participants", form, StringComparison.Ordinal);
        Assert.Contains("Model.AllowGuestParticipants = true;", form, StringComparison.Ordinal);
        Assert.Contains("JS.InvokeAsync<string?>(\"openWishGuestAccessToken\")", join, StringComparison.Ordinal);
        Assert.Contains("href=\"/guest#access=@_guestAccessToken\" data-enhance-nav=\"false\"", join, StringComparison.Ordinal);
        Assert.Contains("$\"#access={_guestAccessToken}\"", join, StringComparison.Ordinal);
        foreach (var page in new[] { register, login })
        {
            Assert.Contains("data-guest-access-choice", page, StringComparison.Ordinal);
            Assert.Contains(">Continue without an account</a>", page, StringComparison.Ordinal);
            Assert.Contains("data-carry-guest-access href=", page, StringComparison.Ordinal);
        }
        Assert.Contains("querySelectorAll('a[data-carry-guest-access]')", script, StringComparison.Ordinal);
        Assert.Contains("/^[0-9A-F]{64}$/.test(token) ? token : null", script, StringComparison.Ordinal);
        Assert.Contains("querySelectorAll('[data-guest-access-choice]')", script, StringComparison.Ordinal);
    }

    private static string ReadComponent(params string[] pathParts)
    {
        var solutionDirectory = FindSolutionDirectory();
        return MarkupSource.Read(Path.Combine([solutionDirectory, .. pathParts]));
    }

    private static string FindSolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenWish.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate OpenWish.slnx.");
    }
}