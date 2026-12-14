using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Shared.RequestModels;

namespace OpenWish.Web.UI.Components.Event;

public partial class EventInvitations
{
    private void PromptMarkAccepted(EventUserModel invitation)
    {
        if (IsInvitationActionBusy)
        {
            return;
        }

        _inlineErrorMessage = null;
        _inlineSuccessMessage = null;
        _markAcceptedError = null;
        _invitationPendingAccept = invitation;
        _markAcceptedName = invitation.UserId is null
            ? invitation.GuestDisplayName ?? SuggestDisplayName(invitation.InviteeEmail)
            : string.Empty;
        _markAcceptedDialog?.Show();
    }

    private Task CloseMarkAcceptedAsync() => _markAcceptedDialog?.CloseAsync() ?? Task.CompletedTask;

    private async Task ConfirmMarkAcceptedAsync()
    {
        if (_isMarkingAccepted || _invitationPendingAccept is not { } invitation)
        {
            return;
        }

        var needsName = invitation.UserId is null;
        if (needsName && string.IsNullOrWhiteSpace(_markAcceptedName))
        {
            _markAcceptedError = UiText.Get("Web.EnterTheNameYourGroupKnowsThemBy");
            return;
        }

        _markAcceptedError = null;
        _isMarkingAccepted = true;
        try
        {
            var userId = await UserContextService.GetUserIdAsync();
            if (string.IsNullOrWhiteSpace(userId))
            {
                _markAcceptedError = UiText.Get("Web.SignInAgainToAddPeopleToThisEvent");
                return;
            }

            var request = new OrganizerAcceptInvitationRequest
            {
                DisplayName = needsName ? _markAcceptedName.Trim() : null
            };
            var accepted = await EventInvitationService.AcceptInvitationForParticipantAsync(EventId, invitation.PublicId, request, userId);
            if (!accepted)
            {
                _markAcceptedError = UiText.Get("Web.WeCouldntAddThemReloadThePageAndTryAgain");
                return;
            }

            var name = needsName ? request.DisplayName! : GetInvitationDisplayName(invitation);
            _isMarkingAccepted = false;
            await CloseMarkAcceptedAsync();
            _invitationPendingAccept = null;
            _inlineSuccessMessage = UiText.Get("Web.IsInTheyllBeIncludedWhenYouDrawNames", name);
            await LoadInvitations();
            await NotifyInvitationsChangedAsync();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Logger.LogWarning(ex, "Organizer could not accept invitation {ParticipantPublicId} for event {EventPublicId}", invitation.PublicId, EventId);
            _markAcceptedError = ex.Message;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to accept invitation {ParticipantPublicId} on behalf of an invitee for event {EventPublicId}", invitation.PublicId, EventId);
            _markAcceptedError = UiText.Get("Web.WeCouldntAddThemCheckYourConnectionAndTryAgain");
        }
        finally
        {
            _isMarkingAccepted = false;
        }
    }

    private static string SuggestDisplayName(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        var localPart = email.Split('@')[0];
        var words = localPart
            .Split(['.', '_', '-', '+'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.All(char.IsLetter))
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant())
            .ToList();
        var suggestion = string.Join(' ', words);
        return suggestion.Length is > 0 and <= 80 ? suggestion : string.Empty;
    }

    private async Task HandleAcceptInvitation(string invitationId)
    {
        await RunInvitationActionAsync(
            invitationId,
            "accept",
            UiText.Get("Web.InvitationAccepted"),
            UiText.Get("Web.InvitationAcceptFailed"),
            userId => EventInvitationService.AcceptEventInvitationByPublicIdAsync(invitationId, userId));
    }

    private async Task HandleRejectInvitation(string invitationId)
    {
        await RunInvitationActionAsync(
            invitationId,
            "reject",
            UiText.Get("Web.InvitationRejected"),
            UiText.Get("Web.InvitationRejectFailed"),
            userId => EventInvitationService.RejectEventInvitationByPublicIdAsync(invitationId, userId));
    }

    private async Task CopyInvitationLinkAsync(EventUserModel invitation)
    {
        var email = invitation.InviteeEmail ?? invitation.User?.Email;
        if (string.IsNullOrWhiteSpace(email))
        {
            _inlineErrorMessage = UiText.Get("Web.ThisInvitationDoesNotHaveAnEmailAddressToMatch");
            return;
        }

        var route = $"/events/{EventId}/accept-invite?email={Uri.EscapeDataString(email)}";
        var invitationLink = NavigationManager.ToAbsoluteUri(route).ToString();
        try
        {
            await JSRuntime.InvokeVoidAsync("navigator.clipboard.writeText", invitationLink);
            _inlineErrorMessage = null;
            _inlineSuccessMessage = UiText.Get("Web.InvitationLinkCopiedForPasteItAnywhereToShare", email);
            await ShowCopiedAsync(invitation.PublicId);
        }
        catch (JSException)
        {
            _inlineErrorMessage = null;
            _inlineSuccessMessage = UiText.Get("Web.CopyIsUnavailableInThisBrowserShareThisLink", invitationLink);
        }
    }

    private async Task ShowCopiedAsync(string invitationId)
    {
        _copiedResetCts?.Cancel();
        _copiedResetCts?.Dispose();
        var cts = new CancellationTokenSource();
        _copiedResetCts = cts;
        _copiedInvitationId = invitationId;
        StateHasChanged();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);
            _copiedInvitationId = null;
        }
        catch (TaskCanceledException)
        {
        }
    }

    private static bool HasStatus(EventUserModel invitation, string status) =>
        string.Equals(invitation.Status, status, StringComparison.OrdinalIgnoreCase);

    private static bool IsAccepted(EventUserModel invitation) =>
        !invitation.Deleted && invitation.IsAccepted && HasStatus(invitation, "Accepted");

    private async Task HandleResendInvitation(string invitationId)
    {
        var name = GetInvitationName(invitationId);
        await RunInvitationActionAsync(
            invitationId,
            "resend",
            UiText.Get("Web.InvitationResentTo", name),
            UiText.Get("Web.InvitationResendFailed", name),
            userId => EventInvitationService.ResendEventInvitationByPublicIdAsync(invitationId, userId));
    }

    private async Task HandleGuestAccess(EventUserModel invitation, bool revoke)
    {
        if (IsInvitationActionBusy)
        {
            return;
        }
        _processingGuestPublicId = invitation.PublicId;
        try
        {
            await RunInvitationActionAsync(
                invitation.PublicId, revoke ? "guest-revoke" : "guest-send",
                revoke ? UiText.Get("Web.PrivateGuestAccessRevoked") : UiText.Get("Web.AFreshPrivateLinkWasEmailedPreviousLinksAndSessionsNoLonger"),
                revoke ? UiText.Get("Web.PrivateAccessCouldntBeRevokedReloadAndTryAgain") : UiText.Get("Web.PrivateAccessCouldntBeEmailedReloadAndResend"),
                userId => revoke
                    ? EventInvitationService.RevokeGuestAccessAsync(EventId, invitation.PublicId, userId)
                    : EventInvitationService.SendGuestAccessAsync(EventId, invitation.PublicId, userId));
        }
        finally
        {
            _processingGuestPublicId = null;
        }
    }

    private bool IsProcessingGuest(EventUserModel invitation, string action) =>
        _processingGuestPublicId == invitation.PublicId && IsProcessingInvitation(invitation.PublicId, action);

    private void PromptGuestRevoke(EventUserModel invitation, bool remove)
    {
        _guestPendingRevoke = invitation;
        _removeGuest = remove;
        _guestRevokeDialog?.Show();
    }

    private Task CloseGuestRevoke() => _guestRevokeDialog?.CloseAsync() ?? Task.CompletedTask;

    private async Task ConfirmGuestRevoke()
    {
        if (_guestPendingRevoke is not null)
        {
            if (_removeGuest)
            {
                var invitation = _guestPendingRevoke;
                await RunInvitationActionAsync(invitation.PublicId, "guest-remove", UiText.Get("Web.GuestRemoved"),
                    UiText.Get("Web.GuestRemovalRequiresReset"),
                    userId => EventInvitationService.RemoveGuestParticipantAsync(EventId, invitation.PublicId, userId));
            }
            else
            {
                await HandleGuestAccess(_guestPendingRevoke, true);
            }
            await CloseGuestRevoke();
        }
    }

    private void PromptCancelInvitation(EventUserModel invitation)
    {
        if (IsInvitationActionBusy)
        {
            return;
        }

        _inlineErrorMessage = null;
        _inlineSuccessMessage = null;
        _invitationPendingCancel = invitation;
        _cancelInvitationDialog?.Show();
    }

    private async Task CloseCancelInvitation()
    {
        if (IsInvitationActionBusy)
        {
            return;
        }

        if (_cancelInvitationDialog is not null)
        {
            await _cancelInvitationDialog.CloseAsync();
        }
    }

    private async Task ConfirmCancelInvitation()
    {
        if (_invitationPendingCancel is null || IsInvitationActionBusy)
        {
            return;
        }

        var invitationId = _invitationPendingCancel.PublicId;
        await HandleCancelInvitation(invitationId);
        if (_cancelInvitationDialog is not null)
        {
            await _cancelInvitationDialog.CloseAsync();
        }
        _invitationPendingCancel = null;
    }

    private async Task HandleCancelInvitation(string invitationId)
    {
        var name = GetInvitationName(invitationId);
        await RunInvitationActionAsync(
            invitationId,
            "cancel",
            UiText.Get("Web.InvitationCanceledFor", name),
            UiText.Get("Web.InvitationCancelFailed", name),
            userId => EventInvitationService.CancelEventInvitationByPublicIdAsync(invitationId, userId));
    }

    private void PromptRemoveParticipant(EventUserModel invitation)
    {
        _inlineErrorMessage = null;
        _inlineSuccessMessage = null;

        if (invitation == null || string.IsNullOrEmpty(invitation.UserId))
        {
            _inlineErrorMessage = UiText.Get("Web.UnableToRemoveThisParticipant");
            return;
        }

        _invitationPendingRemoval = invitation;
        _showRemoveConfirmation = true;
    }

    private void CancelRemoveParticipant()
    {
        if (_isRemovingParticipant)
        {
            return;
        }

        _showRemoveConfirmation = false;
        _invitationPendingRemoval = null;
    }

    private async Task HandleRemoveParticipantAsync()
    {
        if (IsInvitationActionBusy)
        {
            return;
        }

        if (_invitationPendingRemoval == null || string.IsNullOrEmpty(_invitationPendingRemoval.UserId))
        {
            _inlineErrorMessage = UiText.Get("Web.UnableToRemoveThisParticipant");
            _showRemoveConfirmation = false;
            return;
        }

        _inlineErrorMessage = null;
        _inlineSuccessMessage = null;
        _isRemovingParticipant = true;

        try
        {
            var requestorId = await UserContextService.GetUserIdAsync();
            if (string.IsNullOrEmpty(requestorId))
            {
                _inlineErrorMessage = UiText.Get("Web.YouMustBeLoggedInToRemoveParticipants");
                return;
            }

            var removed = await EventService.RemoveUserFromEventByPublicIdAsync(EventId, _invitationPendingRemoval.UserId, requestorId);
            if (!removed)
            {
                _inlineErrorMessage = UiText.Get("Web.ParticipantCouldNotBeRemoved");
                return;
            }

            var removedName = GetInvitationDisplayName(_invitationPendingRemoval);
            _inlineSuccessMessage = UiText.Get("Web.RemovedFromTheEvent", removedName);
            _showRemoveConfirmation = false;
            _invitationPendingRemoval = null;

            await LoadInvitations();
            await NotifyInvitationsChangedAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to remove participant from event {EventPublicId}", EventId);
            _inlineErrorMessage = UiText.Get("Web.TheParticipantCouldntBeRemovedTryAgain");
        }
        finally
        {
            _isRemovingParticipant = false;
        }
    }
}