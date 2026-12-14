using System.Net.Mail;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;

namespace OpenWish.Web.UI.Components.Event;

public partial class EventInvitations
{
    private async Task HandleSendInvitation()
    {
        if (_isSending)
        {
            return;
        }

        _isSending = true;
        _errorMessage = null;
        _successMessage = null;
        _inlineErrorMessage = null;
        _inlineSuccessMessage = null;
        _sendTotal = 0;
        _sendCompleted = 0;
        _sendCurrent = null;
        var attemptedInvitation = false;
        var failedEmailAddresses = new List<string>();

        try
        {
            var userId = await UserContextService.GetUserIdAsync();
            if (string.IsNullOrEmpty(userId))
            {
                _errorMessage = UiText.Get("Web.YouMustBeLoggedInToSendInvitations");
                return;
            }

            if (_inviteMode == "email")
            {
                var addresses = ParsedEmailAddresses;
                var invalidAddresses = EmailAddressTokens
                    .Where(address => !MailAddress.TryCreate(address, out _))
                    .ToList();
                if (addresses.Count == 0)
                {
                    _errorMessage = UiText.Get("Web.EnterAtLeastOneValidEmailAddress");
                    return;
                }

                var invitedAddresses = new List<string>();
                var failedAddresses = new List<string>(invalidAddresses);
                _sendTotal = addresses.Count;
                foreach (var address in addresses)
                {
                    _sendCurrent = address;
                    StateHasChanged();
                    try
                    {
                        attemptedInvitation = true;
                        await EventInvitationService.InviteByEmailToEventByPublicIdAsync(EventId, userId, address);
                        invitedAddresses.Add(address);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning(ex, "Failed to invite {InviteeEmail} to event {EventPublicId}", address, EventId);
                        failedAddresses.Add(address);
                        failedEmailAddresses.Add(address);
                    }
                    _sendCompleted++;
                }

                if (invitedAddresses.Count > 0)
                {
                    _successMessage = invitedAddresses.Count == 1
                        ? UiText.Get("Web.InvitationSentTo", invitedAddresses[0])
                        : UiText.Get("Web.InvitationsSent2", invitedAddresses.Count);
                    _emailsToInvite = string.Join(Environment.NewLine, failedAddresses);
                }

                if (failedAddresses.Count > 0)
                {
                    _errorMessage = UiText.Get("Web.CheckOrRetry", string.Join(", ", failedAddresses));
                }

                if (invitedAddresses.Count == 0)
                {
                    return;
                }
            }
            else
            {
                if (!_selectedFriendIds.Any() && !_selectedPendingInviteEmails.Any())
                {
                    _errorMessage = UiText.Get("Web.PleaseSelectAtLeastOneFriendOrPendingInviteToInvite");
                    return;
                }

                var invitedFriends = new List<(string Id, string Name)>();
                var invitedEmails = new List<string>();
                var failedFriends = new List<string>();
                _sendTotal = _selectedFriendIds.Count + _selectedPendingInviteEmails.Count;

                // Invite confirmed friends by user ID
                foreach (var friendId in _selectedFriendIds.ToList())
                {
                    var friend = _friends?.FirstOrDefault(f => f.Id == friendId);
                    var friendName = friend?.UserName ?? friend?.Email ?? "Friend";
                    _sendCurrent = friendName;
                    StateHasChanged();

                    try
                    {
                        attemptedInvitation = true;
                        await EventInvitationService.InviteUserToEventByPublicIdAsync(EventId, userId, friendId);
                        invitedFriends.Add((friendId, friendName));
                    }
                    catch (HttpRequestException ex)
                    {
                        Logger.LogWarning(ex, "Failed to invite friend {FriendId} to event {EventPublicId}", friendId, EventId);
                        failedFriends.Add(friendName);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, "Unexpected failure inviting friend {FriendId} to event {EventPublicId}", friendId, EventId);
                        failedFriends.Add(friendName);
                    }
                    _sendCompleted++;
                }

                // Invite pending friend invites by email
                foreach (var email in _selectedPendingInviteEmails.ToList())
                {
                    _sendCurrent = email;
                    StateHasChanged();
                    try
                    {
                        attemptedInvitation = true;
                        await EventInvitationService.InviteByEmailToEventByPublicIdAsync(EventId, userId, email);
                        invitedEmails.Add(email);
                    }
                    catch (HttpRequestException ex)
                    {
                        Logger.LogWarning(ex, "Failed to invite pending friend {InviteeEmail} to event {EventPublicId}", email, EventId);
                        failedFriends.Add(email);
                        failedEmailAddresses.Add(email);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, "Unexpected failure inviting pending friend {InviteeEmail} to event {EventPublicId}", email, EventId);
                        failedFriends.Add(email);
                        failedEmailAddresses.Add(email);
                    }
                    _sendCompleted++;
                }

                foreach (var invited in invitedFriends)
                {
                    _selectedFriendIds.Remove(invited.Id);
                }

                foreach (var email in invitedEmails)
                {
                    _selectedPendingInviteEmails.Remove(email);
                }

                var allInvitedNames = invitedFriends.Select(f => f.Name).Concat(invitedEmails).ToList();
                if (allInvitedNames.Any())
                {
                    _successMessage = BuildFriendInviteSuccessMessage(allInvitedNames);
                }

                if (failedFriends.Any())
                {
                    _errorMessage = failedFriends.Count == 1
                        ? UiText.Get("Web.CouldNotInvite", failedFriends[0])
                        : UiText.Get("Web.CouldNotInviteFriends", failedFriends.Count, string.Join(", ", failedFriends));
                }

                if (!allInvitedNames.Any())
                {
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to send invitations for event {EventPublicId}", EventId);
            _errorMessage = UiText.Get("Web.InvitationsCouldntBeSentCheckTheAddressesAndTryAgain");
        }
        finally
        {
            if (attemptedInvitation)
            {
                await LoadInvitations();
                if (AllowGuests && failedEmailAddresses.Any(email =>
                    _invitations.Any(invitation => invitation.UserId is null &&
                        string.Equals(invitation.InviteeEmail, email, StringComparison.OrdinalIgnoreCase))))
                {
                    _errorMessage = UiText.Get("Web.SomePrivateInvitationsAlreadyExistButTheirEmailWasntSentUseResend");
                }
            }
            _isSending = false;
            _sendTotal = 0;
            _sendCompleted = 0;
            _sendCurrent = null;
            if (attemptedInvitation)
            {
                await NotifyInvitationsChangedAsync();
            }
        }
    }

    private Task SetInviteModeEmailAsync()
    {
        _inviteMode = "email";
        return Task.CompletedTask;
    }

    private async Task SetInviteModeFriendsAsync()
    {
        _inviteMode = "friends";
        await EnsureFriendsLoadedAsync();
    }

    private async Task EnsureFriendsLoadedAsync()
    {
        if (_inviteMode != "friends" || (_friends != null && _pendingFriendInvites != null))
        {
            return;
        }

        try
        {
            _friendsLoadError = null;
            var userId = await UserContextService.GetUserIdAsync();
            if (string.IsNullOrEmpty(userId))
            {
                _errorMessage = UiText.Get("Web.YouMustBeLoggedInToViewYourFriends");
                _friends = new List<ApplicationUserModel>();
                _pendingFriendInvites = new List<PendingFriendInviteModel>();
                return;
            }

            // Load confirmed friends
            var friends = await FriendService.GetFriendsAsync(userId);
            _friends = friends
                .OrderBy(f => f.UserName ?? f.Email ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Circles only speed up picking people, so a failure here leaves the friend list usable.
            try
            {
                _circles = (await CircleService.GetCirclesAsync(userId)).Where(circle => circle.Members.Count > 0).ToList();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to load circles for event invitation {EventPublicId}", EventId);
                _circles = [];
            }

            // Load pending friend invites (email-based invites to non-registered users)
            var pendingInvites = await FriendService.GetPendingFriendInvitesAsync(userId);
            _pendingFriendInvites = pendingInvites
                .OrderBy(p => p.Email, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load friends for event invitation {EventPublicId}", EventId);
            _friendsLoadError = UiText.Get("Web.WeCouldntLoadYourFriendsTryAgain");
            _friends = null;
            _pendingFriendInvites = null;
        }
    }

    private async Task RetryFriendsAsync()
    {
        _friendsLoadError = null;
        await EnsureFriendsLoadedAsync();
    }

    private List<ApplicationUserModel> InvitableCircleMembers(CircleModel circle) =>
        (_friends ?? [])
            .Where(friend => circle.Members.Any(member => member.UserId == friend.Id) && !IsAlreadyInvited(friend))
            .ToList();

    private void SelectCircle(CircleModel circle)
    {
        var invitable = InvitableCircleMembers(circle);
        foreach (var friend in invitable)
        {
            _selectedFriendIds.Add(friend.Id);
        }

        _friendSearchTerm = string.Empty;
        var alreadyInvited = circle.Members.Count - invitable.Count;
        _circleSelectionMessage = invitable.Count switch
        {
            0 => UiText.Get("Web.EveryoneInIsAlreadyInvited", circle.Name),
            _ when alreadyInvited > 0 => UiText.Get("Web.SelectedFromAlreadyInvited", invitable.Count, circle.Name, alreadyInvited),
            _ => UiText.Get("Web.SelectedAllFrom", invitable.Count, circle.Name)
        };
    }

    private void ToggleFriendSelection(string friendId, bool isSelected)
    {
        if (string.IsNullOrEmpty(friendId))
        {
            return;
        }

        if (isSelected)
        {
            _selectedFriendIds.Add(friendId);
        }
        else
        {
            _selectedFriendIds.Remove(friendId);
        }
    }

    private void TogglePendingInviteSelection(string email, bool isSelected)
    {
        if (string.IsNullOrEmpty(email))
        {
            return;
        }

        if (isSelected)
        {
            _selectedPendingInviteEmails.Add(email);
        }
        else
        {
            _selectedPendingInviteEmails.Remove(email);
        }
    }

    private static bool IsChecked(object? value) => value is bool selected && selected;

    private static string BuildFriendInviteSuccessMessage(IReadOnlyList<string> friendNames)
    {
        if (friendNames.Count == 0)
        {
            return string.Empty;
        }

        if (friendNames.Count == 1)
        {
            return UiText.Get("Web.InvitationSentTo", friendNames[0]);
        }

        var previewNames = friendNames.Take(3).ToList();
        var suffix = friendNames.Count > previewNames.Count
            ? UiText.Get("Web.AndMore", friendNames.Count - previewNames.Count)
            : string.Empty;

        return UiText.Get("Web.InvitationsSentTo", string.Join(", ", previewNames), suffix);
    }

    private IReadOnlyList<string> EmailAddressTokens =>
        _emailsToInvite.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static IReadOnlyList<string> ParseEmailAddresses(string value) =>
        value.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(address => MailAddress.TryCreate(address, out var parsed) ? parsed.Address : null)
            .Where(address => address is not null)
            .Select(address => address!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}