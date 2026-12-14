using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;

namespace OpenWish.Web.UI.Components.Pages.Wishlists;

public partial class ManageWishlist
{
    private async Task RefreshEventsAsync()
    {
        _loadingEvents = true;
        _eventLoadErrorMessage = null;

        if (string.IsNullOrEmpty(_currentUserId))
        {
            _availableEvents.Clear();
            _attachedEvent = null;
            _loadingEvents = false;
            return;
        }

        try
        {
            var events = (await EventService.GetUserEventsAsync(_currentUserId)).ToList();
            var attachedEventPublicId = AttachedEventPublicId;
            _availableEvents = events
                .Where(e => attachedEventPublicId is null || e.PublicId != attachedEventPublicId)
                .OrderBy(e => e.Date)
                .ToList();

            if (attachedEventPublicId is not null)
            {
                _attachedEvent = await EventService.GetEventByPublicIdAsync(attachedEventPublicId, _currentUserId);
            }
            else
            {
                _attachedEvent = null;
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load events for wishlist {WishlistId}", WishlistId);
            _availableEvents.Clear();
            _eventLoadErrorMessage = UiText.Get("Web.WeCouldntLoadEventConnectionsTryAgain");

            if (AttachedEventPublicId is string eventPublicId)
            {
                try
                {
                    _attachedEvent = await EventService.GetEventByPublicIdAsync(eventPublicId, _currentUserId);
                }
                catch (Exception innerEx)
                {
                    Logger.LogWarning(innerEx, "Failed to fetch event {EventId} for wishlist {WishlistId}", eventPublicId, WishlistId);
                    _attachedEvent = null;
                }
            }
        }
        finally
        {
            _loadingEvents = false;
        }
    }

    // EventId is not serialized, so the attached event is identified by the event summary's public id.
    private string? AttachedEventPublicId =>
        _wishlist?.Event?.PublicId is { Length: > 0 } eventPublicId ? eventPublicId : null;

    private async Task AttachToSelectedEventAsync()
    {
        if (string.IsNullOrEmpty(_selectedEventId) || _wishlist == null || string.IsNullOrEmpty(_currentUserId))
        {
            return;
        }

        var eventPublicId = _selectedEventId;

        await ExecuteEventAction(async () =>
        {
            var selectedEvent = await EventService.GetEventByPublicIdAsync(eventPublicId, _currentUserId);
            await EventService.AttachWishlistByPublicIdAsync(selectedEvent.PublicId, WishlistId, _currentUserId);
            _wishlist.Event = selectedEvent;
            _attachedEvent = selectedEvent;
            _eventStatusMessage = UiText.Get("Web.AttachedTo", _attachedEvent.Name);
            _selectedEventId = null;
        });
    }

    private async Task DetachFromEventAsync()
    {
        if (_attachedEvent == null || _wishlist == null || string.IsNullOrEmpty(_currentUserId))
        {
            return;
        }

        var eventPublicId = _attachedEvent.PublicId;
        var eventName = _attachedEvent.Name;

        await ExecuteEventAction(async () =>
        {
            var removed = await EventService.DetachWishlistByPublicIdAsync(eventPublicId, WishlistId, _currentUserId);
            if (removed)
            {
                _wishlist.EventId = null;
                _wishlist.Event = null;
                _attachedEvent = null;
                _eventStatusMessage = UiText.Get("Web.RemovedThisWishlistFrom", eventName);
            }
        });
    }

    private async Task ExecuteEventAction(Func<Task> action)
    {
        if (_eventBusy)
        {
            return;
        }

        try
        {
            _eventBusy = true;
            _eventErrorMessage = null;
            _eventStatusMessage = null;

            await action();
            await RefreshEventsAsync();
        }
        catch (HttpRequestException ex)
        {
            Logger.LogError(ex, "Network error updating events for wishlist {WishlistId}", WishlistId);
            _eventErrorMessage = UiText.Get("Web.WeCouldntReachTheServerPleaseTryAgain");
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.LogWarning(ex, "Unauthorized attempt to modify event assignment for wishlist {WishlistId}", WishlistId);
            _eventErrorMessage = UiText.Get("Web.YouDoNotHavePermissionToUpdateEventAssociations");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unexpected error updating event association for wishlist {WishlistId}", WishlistId);
            _eventErrorMessage = UiText.Get("Web.WeCouldntUpdateTheEventConnectionTryAgain");
        }
        finally
        {
            _eventBusy = false;
            StateHasChanged();
        }
    }

    private static string GetEventOptionLabel(EventModel evt)
    {
        return $"{evt.Name} ({evt.Date.ToString(UiText.Get("Date.ShortDate"))})";
    }

    private static string GetFriendName(ApplicationUserModel friend) =>
        friend.UserName ?? friend.Email ?? UiText.Get("Web.ThisFriend");
}